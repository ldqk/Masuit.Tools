using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Masuit.Tools.Logging;

namespace Masuit.Tools.Net;

/// <summary>部分下载器</summary>
public class PartialDownloader
{
    /// <summary>这部分完成事件</summary>
    public event EventHandler DownloadPartCompleted;
    /// <summary>部分下载进度改变事件</summary>
    public event EventHandler DownloadPartProgressChanged;
    /// <summary>部分下载停止事件</summary>
    public event EventHandler DownloadPartStopped;

    private readonly AsyncOperation _aop = AsyncOperationManager.CreateOperation(null);
    private readonly object _sync = new();
    private readonly ManualResetEventSlim _resume = new(true);
    private CancellationTokenSource _cancellation;
    private long _to;
    private long _totalBytesRead;
    private long _contentLength;
    private int _speed;
    private bool _stopped;
    private bool _completed;

    /// <summary>下载已停止</summary>
    public bool Stopped { get { lock (_sync) return _stopped; } }
    /// <summary>下载已完成</summary>
    public bool Completed { get { lock (_sync) return _completed; } }
    /// <summary>下载进度</summary>
    public int Progress { get; private set; }
    /// <summary>下载目录</summary>
    public string Directory { get; }
    /// <summary>文件名</summary>
    public string FileName { get; }
    /// <summary>已读字节数</summary>
    public long TotalBytesRead { get { lock (_sync) return _totalBytesRead; } }
    /// <summary>内容长度</summary>
    public long ContentLength { get { lock (_sync) return _contentLength; } private set { lock (_sync) _contentLength = value; } }
    /// <summary>RangeAllowed</summary>
    public bool RangeAllowed { get; }
    /// <summary>url</summary>
    public string Url { get; }
    /// <summary>to</summary>
    public long To
    {
        get { lock (_sync) return _to; }
        set { lock (_sync) { _to = value; _contentLength = _to - From + 1; } }
    }
    /// <summary>from</summary>
    public long From { get; }
    /// <summary>当前位置</summary>
    public long CurrentPosition { get { lock (_sync) return From + _totalBytesRead - 1; } }
    /// <summary>剩余字节数</summary>
    public long RemainingBytes { get { lock (_sync) return _contentLength - _totalBytesRead; } }
    /// <summary>完整路径</summary>
    public string FullPath => Path.Combine(Directory, FileName);
    /// <summary>下载速度</summary>
    public int SpeedInBytes => Completed || Stopped ? 0 : Volatile.Read(ref _speed);

    /// <summary>部分块下载</summary>
    public PartialDownloader(string url, string dir, string fileGuid, long from, long to, bool rangeAllowed)
    {
        Url = url;
        Directory = dir;
        FileName = fileGuid;
        From = from;
        _to = to;
        RangeAllowed = rangeAllowed;
        _contentLength = to >= from ? to - from + 1 : -1;
    }

    internal bool TrySplit(long minimumRemaining, out long from, out long to)
    {
        lock (_sync)
        {
            long remaining = _contentLength - _totalBytesRead;
            if (_stopped || _completed || !RangeAllowed || remaining < minimumRemaining * 2)
            {
                from = to = 0;
                return false;
            }
            from = From + _totalBytesRead + remaining / 2;
            to = _to;
            _to = from - 1;
            _contentLength = _to - From + 1;
            return true;
        }
    }

    internal async Task DownloadAsync(HttpDownloadTransport transport, Action progress, CancellationToken cancellationToken,
        long expectedSize, EntityTagHeaderValue etag, DateTimeOffset? lastModified)
    {
        CancellationToken token;
        lock (_sync)
        {
            _stopped = false;
            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            token = _cancellation.Token;
        }
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using (var request = transport.CreateRequest(Url, RangeAllowed))
            {
                if (RangeAllowed)
                {
                    request.Headers.Range = new RangeHeaderValue(From, To);
                    if (etag != null) request.Headers.IfRange = new RangeConditionHeaderValue(etag);
                    else if (lastModified.HasValue) request.Headers.IfRange = new RangeConditionHeaderValue(lastModified.Value);
                }
                using (var response = await (RangeAllowed ? transport.RangeClient : transport.Client)
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    if (RangeAllowed)
                    {
                        var range = response.Content.Headers.ContentRange;
                        if (response.StatusCode != HttpStatusCode.PartialContent || range == null ||
                            range.From != From || range.To != request.Headers.Range.Ranges.First().To ||
                            (expectedSize >= 0 && range.Length != expectedSize) ||
                            response.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                            throw new IOException("The server returned an invalid byte range.");
                    }
                    else
                        ContentLength = transport.AutomaticDecompressionEnabled
                            ? -1
                            : response.Content.Headers.ContentLength ?? -1;

                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var file = new FileStream(FullPath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536, true))
                    {
                        var buffer = new byte[65536];
                        while (true)
                        {
                            _resume.Wait(token);
                            int read = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                            if (read == 0) break;
                            int write;
                            lock (_sync)
                            {
                                long remaining = _contentLength < 0 ? read : _contentLength - _totalBytesRead;
                                write = (int)Math.Min(read, Math.Max(0, remaining));
                                // Reserve the bytes before a concurrent worker can split this range.
                                _totalBytesRead += write;
                            }
                            if (write > 0)
                                await file.WriteAsync(buffer, 0, write).ConfigureAwait(false);
                            Volatile.Write(ref _speed, (int)Math.Min(int.MaxValue, TotalBytesRead / Math.Max(1, stopwatch.Elapsed.TotalSeconds)));
                            long length = ContentLength;
                            int percent = length > 0 ? (int)(TotalBytesRead * 100d / length) : 0;
                            if (percent != Progress)
                            {
                                Progress = percent;
                                _aop.Post(_ => DownloadPartProgressChanged?.Invoke(this, EventArgs.Empty), null);
                            }
                            progress?.Invoke();
                            if (length >= 0 && TotalBytesRead >= length) break;
                        }
                    }
                }
            }
            lock (_sync)
            {
                if (_contentLength >= 0 && _totalBytesRead != _contentLength)
                    throw new EndOfStreamException("The response ended before the requested range was received.");
                if (_contentLength < 0) _contentLength = _totalBytesRead;
                _completed = true;
            }
            _aop.Post(_ => DownloadPartCompleted?.Invoke(this, EventArgs.Empty), null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            lock (_sync) _stopped = true;
            _aop.Post(_ => DownloadPartStopped?.Invoke(this, EventArgs.Empty), null);
        }
        finally
        {
            lock (_sync)
            {
                _cancellation.Dispose();
                _cancellation = null;
            }
        }
    }

    /// <summary>启动下载</summary>
    public void Start(Action<HttpWebRequest> config)
    {
        _ = StartStandaloneAsync(config);
    }

    private async Task StartStandaloneAsync(Action<HttpWebRequest> config)
    {
        try
        {
            using (var transport = new HttpDownloadTransport(Url, config))
                await DownloadAsync(transport, null, CancellationToken.None, -1, null, null).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogManager.Error(ex);
        }
    }

    /// <summary>下载停止</summary>
    public void Stop()
    {
        lock (_sync)
        {
            _stopped = true;
            _cancellation?.Cancel();
        }
    }
    /// <summary>暂停等待下载</summary>
    public void Wait() => _resume.Reset();
    /// <summary>稍后唤醒</summary>
    public void ResumeAfterWait() => _resume.Set();
}

internal sealed class HttpDownloadTransport : IDisposable
{
    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/80.0.3987.122 Safari/537.36";
    private readonly WebHeaderCollection _headers;
    private readonly string _originalOrigin;
#if NET45
    private readonly int _connectionLimit;
#endif
    internal HttpClient Client { get; }
    internal HttpClient RangeClient { get; }
    internal bool AutomaticDecompressionEnabled { get; }

    internal HttpDownloadTransport(string url, Action<HttpWebRequest> configure, int connectionLimit = 1)
    {
#if NET45
        _connectionLimit = Math.Max(1, connectionLimit);
#endif
        var legacy = (HttpWebRequest)WebRequest.Create(url);
        _originalOrigin = new Uri(url).GetLeftPart(UriPartial.Authority);
        legacy.UserAgent = DefaultUserAgent;
        configure?.Invoke(legacy);
        AutomaticDecompressionEnabled = legacy.AutomaticDecompression != DecompressionMethods.None;
        _headers = legacy.Headers;
        Client = CreateClient(legacy, legacy.AutomaticDecompression);
        RangeClient = legacy.AutomaticDecompression == DecompressionMethods.None
            ? Client : CreateClient(legacy, DecompressionMethods.None);
    }

    private static HttpClient CreateClient(HttpWebRequest legacy, DecompressionMethods decompression)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = legacy.AllowAutoRedirect,
            MaxAutomaticRedirections = legacy.MaximumAutomaticRedirections,
            AutomaticDecompression = decompression,
            UseDefaultCredentials = legacy.UseDefaultCredentials,
            Credentials = legacy.Credentials,
            UseCookies = legacy.CookieContainer != null,
            Proxy = legacy.Proxy,
            UseProxy = legacy.Proxy != null
        };
        if (legacy.CookieContainer != null) handler.CookieContainer = legacy.CookieContainer;
        var client = new HttpClient(handler);
        if (legacy.Timeout != Timeout.Infinite) client.Timeout = TimeSpan.FromMilliseconds(legacy.Timeout);
        return client;
    }

    internal HttpRequestMessage CreateRequest(string url, bool range = false)
    {
#if NET45
        var servicePoint = ServicePointManager.FindServicePoint(new Uri(url));
        if (servicePoint.ConnectionLimit < _connectionLimit) servicePoint.ConnectionLimit = _connectionLimit;
#endif
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        var targetOrigin = new Uri(url).GetLeftPart(UriPartial.Authority);
        var headers = string.Equals(_originalOrigin, targetOrigin, StringComparison.OrdinalIgnoreCase)
            ? _headers.AllKeys
            : Array.Empty<string>();
        foreach (var name in headers.Where(name => !request.Headers.TryAddWithoutValidation(name, _headers.GetValues(name))))
        {
            request.Dispose();
            throw new NotSupportedException("The request header cannot be used with HttpClient: " + name);
        }
        if (range)
        {
            request.Headers.AcceptEncoding.Clear();
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        }
        return request;
    }

    public void Dispose()
    {
        if (RangeClient != Client) RangeClient.Dispose();
        Client.Dispose();
    }
}
