using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Masuit.Tools.Logging;

namespace Masuit.Tools.Net;

/// <summary>文件合并改变事件</summary>
public delegate void FileMergeProgressChangedEventHandler(object sender, int e);

/// <summary>多线程下载器</summary>
public class MultiThreadDownloader
{
    private const long MinimumSplitSize = 256 * 1024;
    private readonly object _sync = new();
    private readonly AsyncOperation _aop;
    private string _url;
    private bool _rangeAllowed;
    private bool _paused;
    private bool _resumePending;
    private bool _started;
    private bool _merged;
    private long _pauseVersion;
    private Task _run;
    private CancellationTokenSource _cancellation;
    private Action<HttpWebRequest> _requestConfigure;
    private EntityTagHeaderValue _etag;
    private DateTimeOffset? _lastModified;

    /// <summary>RangeAllowed</summary>
    public bool RangeAllowed { get => _rangeAllowed; set => _rangeAllowed = value; }
    /// <summary>临时文件夹</summary>
    public string TempFileDirectory { get; set; }
    /// <summary>url地址</summary>
    public string Url { get => _url; set => _url = value; }
    /// <summary>第几部分</summary>
    public int NumberOfParts { get; set; }
    /// <summary>已接收字节数</summary>
    public long TotalBytesReceived { get { lock (_sync) return PartialDownloaderList.Sum(t => t.TotalBytesRead); } }
    /// <summary>总进度</summary>
    public float TotalProgress { get; private set; }
    /// <summary>文件大小；未知长度下载期间为 -1。</summary>
    public long Size { get; private set; }
    /// <summary>下载速度</summary>
    public float TotalSpeedInBytes { get { lock (_sync) return PartialDownloaderList.Sum(t => (long)t.SpeedInBytes); } }
    /// <summary>下载块</summary>
    public List<PartialDownloader> PartialDownloaderList { get; }
    /// <summary>文件路径</summary>
    public string FilePath { get; set; }

    /// <summary>总下载进度更新事件</summary>
    public event EventHandler TotalProgressChanged;
    /// <summary>文件合并完成事件</summary>
    public event EventHandler FileMergedComplete;
    /// <summary>文件合并事件</summary>
    public event FileMergeProgressChangedEventHandler FileMergeProgressChanged;
    /// <summary>下载或合并失败事件。未订阅时错误写入日志。</summary>
    public event Action<Exception> DownloadFailed;

    /// <summary>多线程下载管理器</summary>
    public MultiThreadDownloader(string sourceUrl, string tempDir, string savePath, int numOfParts)
    {
        _url = sourceUrl;
        NumberOfParts = numOfParts;
        TempFileDirectory = tempDir;
        FilePath = savePath;
        PartialDownloaderList = new List<PartialDownloader>();
        _aop = AsyncOperationManager.CreateOperation(null);
    }

    /// <summary>多线程下载管理器</summary>
    public MultiThreadDownloader(string sourceUrl, string savePath, int numOfParts)
        : this(sourceUrl, Path.GetTempPath(), savePath, numOfParts) { }

    /// <summary>多线程下载管理器</summary>
    public MultiThreadDownloader(string sourceUrl, string savePath)
        : this(sourceUrl, savePath, Environment.ProcessorCount * 2) { }

    private async Task RunAsync(bool initial, CancellationToken token)
    {
        try
        {
            using var transport = new HttpDownloadTransport(_url, _requestConfigure, NumberOfParts);
            List<PartialDownloader> parts;
            if (initial)
            {
                var probe = await ProbeAsync(transport, _url, token).ConfigureAwait(false);
                lock (_sync)
                {
                    Size = probe.Size;
                    _rangeAllowed = probe.RangeAllowed;
                    _url = probe.Url;
                    _etag = probe.ETag;
                    _lastModified = probe.LastModified;
                    var count = _rangeAllowed && Size > 0 ? (int)Math.Min(NumberOfParts, Math.Max(1L, Size / (25 * 1024))) : 1;
                    if (!_rangeAllowed) NumberOfParts = 1;
                    Directory.CreateDirectory(TempFileDirectory);
                    for (int i = 0; i < count; i++)
                    {
                        long start = Size > 0 ? Size / count * i : 0;
                        long end = Size > 0 ? (i == count - 1 ? Size - 1 : Size / count * (i + 1) - 1) : -1;
                        PartialDownloaderList.Add(NewPart(start, end, _rangeAllowed));
                    }
                    parts = PartialDownloaderList.ToList();
                }
            }
            else
            {
                lock (_sync)
                {
                    if (!_rangeAllowed)
                    {
                        foreach (var part in PartialDownloaderList.Where(part => File.Exists(part.FullPath))) File.Delete(part.FullPath);
                        PartialDownloaderList.Clear();
                        PartialDownloaderList.Add(NewPart(0, Size - 1, false));
                    }
                    else
                    {
                        foreach (var part in PartialDownloaderList.ToArray())
                        {
                            if (part.Completed || part.RemainingBytes <= 0)
                            {
                                continue;
                            }

                            long from = part.CurrentPosition + 1;
                            long to = part.To;
                            if (part.TotalBytesRead == 0)
                            {
                                PartialDownloaderList.Remove(part);
                                if (File.Exists(part.FullPath)) File.Delete(part.FullPath);
                            }
                            else
                                part.To = part.CurrentPosition;
                            PartialDownloaderList.Add(NewPart(from, to, true));
                        }
                    }
                    parts = PartialDownloaderList.Where(p => !p.Completed && !p.Stopped).ToList();
                }
            }
            await Task.WhenAll(parts.Select(part => WorkerAsync(part, transport, token))).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (Size < 0) Size = PartialDownloaderList.Sum(p => p.TotalBytesRead);
                if (PartialDownloaderList.Sum(p => p.TotalBytesRead) != Size)
                    throw new EndOfStreamException("The downloaded file is incomplete.");
                if (_merged) return;
                _merged = true;
            }
            UpdateProgress();
            MergeParts();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            lock (_sync) _cancellation?.Cancel();
            if (DownloadFailed != null)
                _aop.Post(_ => DownloadFailed?.Invoke(ex), null);
            else
                LogManager.Error(ex);
        }
    }

    private async Task WorkerAsync(PartialDownloader part, HttpDownloadTransport transport, CancellationToken token)
    {
        while (part != null)
        {
            try
            {
                await part.DownloadAsync(transport, UpdateProgress, token, Size, _etag, _lastModified).ConfigureAwait(false);
            }
            catch
            {
                lock (_sync) _cancellation.Cancel();
                throw;
            }
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                part = null;
                foreach (var candidate in PartialDownloaderList.OrderByDescending(p => p.RemainingBytes))
                {
                    if (candidate.TrySplit(MinimumSplitSize, out long from, out long to))
                    {
                        part = NewPart(from, to, true);
                        PartialDownloaderList.Add(part);
                        break;
                    }
                }
            }
        }
    }

    private PartialDownloader NewPart(long from, long to, bool rangeAllowed) =>
        new(_url, TempFileDirectory, Guid.NewGuid().ToString(), from, to, rangeAllowed);

    private void UpdateProgress()
    {
        lock (_sync)
        {
            if (Size < 0) return;
            int percent = Size == 0 ? 100 : (int)(PartialDownloaderList.Sum(p => p.TotalBytesRead) * 100d / Size);
            if (TotalProgress == percent) return;
            TotalProgress = percent;
        }
        _aop.Post(_ => TotalProgressChanged?.Invoke(this, EventArgs.Empty), null);
    }

    private void MergeParts()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath));
        Directory.CreateDirectory(directory);
        long written = 0;
        int lastProgress = 0;
        using (var output = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            foreach (var part in PartialDownloaderList.OrderBy(p => p.From))
            {
                using (var input = File.OpenRead(part.FullPath))
                {
                    var buffer = new byte[65536];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, count);
                        written += count;
                        int percent = Size == 0 ? 100 : (int)(written * 100d / Size);
                        if (percent != lastProgress)
                        {
                            lastProgress = percent;
                            int progress = percent;
                            _aop.Post(_ => FileMergeProgressChanged?.Invoke(this, progress), null);
                        }
                    }
                }
            }
        }
        foreach (var part in PartialDownloaderList) File.Delete(part.FullPath);
        _aop.Post(_ => FileMergedComplete?.Invoke(this, EventArgs.Empty), null);
    }

    /// <summary>暂停或继续</summary>
    public static void WaitOrResumeAll(List<PartialDownloader> list, bool wait)
    {
        foreach (var item in list)
            if (wait) item.Wait(); else item.ResumeAfterWait();
    }

    /// <summary>
    /// 配置请求。支持常见请求头、代理、凭据、Cookie、重定向、解压和超时；
    /// 其他 HttpWebRequest 专有设置不会应用于 HttpClient。
    /// 配置在每次开始或恢复下载时执行一次。
    /// </summary>
    public void Configure(Action<HttpWebRequest> config) => _requestConfigure = config;

    private static async Task<(long Size, bool RangeAllowed, string Url, EntityTagHeaderValue ETag, DateTimeOffset? LastModified)> ProbeAsync(HttpDownloadTransport transport, string url, CancellationToken token)
    {
        using (var request = transport.CreateRequest(url, true))
        {
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using (var response = await transport.RangeClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && range?.Length == 0)
                    return (0, false, response.RequestMessage.RequestUri.ToString(), null, null);
                response.EnsureSuccessStatusCode();
                bool supported = response.StatusCode == HttpStatusCode.PartialContent &&
                    range?.From == 0 && range.To == 0 && range.Length.HasValue && response.Content.Headers.ContentEncoding.All(encoding => encoding.Equals("identity", StringComparison.OrdinalIgnoreCase));
                if (response.StatusCode == HttpStatusCode.PartialContent && !supported)
                    throw new IOException("The server returned an invalid range probe response.");
                return (supported ? range.Length.Value :
                        response.Content.Headers.ContentEncoding.Count > 0 ? -1 : response.Content.Headers.ContentLength ?? -1,
                    supported, response.RequestMessage.RequestUri.ToString(),
                    response.Headers.ETag is {IsWeak: false} ? response.Headers.ETag : null,
                    response.Content.Headers.LastModified);
            }
        }
    }

    /// <summary>获取内容长度</summary>
    public long GetContentLength(ref bool rangeAllowed, ref string redirectedUrl)
    {
        using (var transport = new HttpDownloadTransport(_url, _requestConfigure, NumberOfParts))
        {
            var result = ProbeAsync(transport, _url, CancellationToken.None).GetAwaiter().GetResult();
            rangeAllowed = result.RangeAllowed;
            redirectedUrl = result.Url;
            return result.Size;
        }
    }

    /// <summary>暂停下载</summary>
    public void Pause()
    {
        lock (_sync)
        {
            if (!_started || _merged) return;
            _paused = true;
            _pauseVersion++;
            _resumePending = false;
            _cancellation.Cancel();
        }
    }

    /// <summary>开始下载</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_started) throw new InvalidOperationException("The download has already started.");
            if (NumberOfParts < 1) throw new ArgumentOutOfRangeException(nameof(NumberOfParts));
            if (string.IsNullOrEmpty(TempFileDirectory)) TempFileDirectory = Path.GetTempPath();
            _started = true;
            _cancellation = new CancellationTokenSource();
            _run = Task.Run(() => RunAsync(true, _cancellation.Token));
        }
    }

    /// <summary>唤醒下载</summary>
    public void Resume()
    {
        lock (_sync)
        {
            if (!_paused || _resumePending || _merged) return;
            _resumePending = true;
            _ = ResumeAsync(_run, _pauseVersion);
        }
    }

    private async Task ResumeAsync(Task previous, long pauseVersion)
    {
        await previous.ConfigureAwait(false);
        lock (_sync)
        {
            if (pauseVersion != _pauseVersion) return;
            _resumePending = false;
            if (!_paused || _merged) return;
            _paused = false;
            _cancellation.Dispose();
            _cancellation = new CancellationTokenSource();
            bool initial = PartialDownloaderList.Count == 0;
            _run = Task.Run(() => RunAsync(initial, _cancellation.Token));
        }
    }
}
