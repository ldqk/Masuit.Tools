using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Masuit.Tools.Net.Tests;

public class MultiThreadDownloaderTests
{
    [Fact]
    public async Task SplitsSlowRangesAndPreservesContentAndHeaders()
    {
        using var server = new TestServer(4 * 1024 * 1024) { SlowFirstRange = true };
        using var files = new TestFiles();
        await File.WriteAllBytesAsync(files.Output, new byte[server.Data.Length + 100]);
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 4);
        downloader.Configure(request => request.Headers.Add("X-Download-Test", "configured"));
        var completion = Completion(downloader);

        downloader.Start();
        await completion.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
        Assert.True(server.Ranges.Count > 5, "A finished worker should split the slow remaining range.");
        Assert.All(server.Headers, value => Assert.Equal("configured", value));
        Assert.Equal(100, downloader.TotalProgress);
        Assert.Empty(Directory.GetFiles(files.Directory).Where(f => f != files.Output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PauseAndImmediateResumePreservesContent(bool rangeAllowed)
    {
        using var server = new TestServer(2 * 1024 * 1024) { RangeAllowed = rangeAllowed, SlowAll = true };
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 4);
        var completion = Completion(downloader);
        downloader.Start();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (downloader.TotalBytesReceived < 32768 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(downloader.TotalBytesReceived >= 32768);
        downloader.Pause();
        downloader.Resume();

        await completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
    }

    [Fact]
    public async Task RejectsServerIgnoringRangeAfterProbe()
    {
        using var server = new TestServer(1024 * 1024) { IgnoreRangeAfterProbe = true };
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 4);
        var completion = Completion(downloader);
        downloader.Start();

        var error = await Assert.ThrowsAsync<IOException>(() => completion.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Contains("range", error.Message);
        Assert.False(File.Exists(files.Output));
    }

    [Fact]
    public async Task DownloadsUnknownLengthWithoutRanges()
    {
        using var server = new TestServer(131072) { RangeAllowed = false, UnknownLength = true };
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 4);
        var completion = Completion(downloader);
        downloader.Start();

        await completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
        Assert.Equal(server.Data.Length, downloader.Size);
    }

    [Fact]
    public async Task DownloadsEmptyFile()
    {
        using var server = new TestServer(0);
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 4);
        var completion = Completion(downloader);
        downloader.Start();

        await completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(await File.ReadAllBytesAsync(files.Output));
        Assert.Equal(100, downloader.TotalProgress);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticDecompressionPreservesDownloadedBytes(bool rangeAllowed)
    {
        using var server = new TestServer(1024 * 1024) { RangeAllowed = rangeAllowed, CompressWhenAccepted = true };
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 3);
        downloader.Configure(request => request.AutomaticDecompression = DecompressionMethods.GZip);
        var completion = Completion(downloader);
        downloader.Start();

        await completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
        Assert.Equal("identity", server.Encodings.First());
        if (rangeAllowed)
            Assert.All(server.Encodings, value => Assert.Equal("identity", value));
        else
            Assert.Contains(server.Encodings, value => value.Contains("gzip"));
    }

    [Fact]
    public async Task DoesNotForwardConfiguredHeadersAcrossRedirectOrigins()
    {
        using var server = new TestServer(131072);
        server.RedirectTo = server.Url.Replace("127.0.0.1", "localhost");
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 1);
        downloader.Configure(request => request.Headers[HttpRequestHeader.Authorization] = "Bearer configured");
        var completion = Completion(downloader);

        downloader.Start();
        await completion.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
        Assert.Contains(server.RequestHeaders, request => request.Host == "127.0.0.1" && request.Header == "Bearer configured");
        Assert.All(server.RequestHeaders.Where(request => request.Host == "localhost"), request => Assert.Empty(request.Header));
    }

    [Fact]
    public async Task SendsIfRangeWithStrongValidator()
    {
        using var server = new TestServer(1024 * 1024);
        using var files = new TestFiles();
        var downloader = new MultiThreadDownloader(server.Url, files.Directory, files.Output, 3);
        var completion = Completion(downloader);
        downloader.Start();

        await completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(server.Data, await File.ReadAllBytesAsync(files.Output));
        Assert.All(server.IfRanges.Skip(1), value => Assert.Equal("\"test-version\"", value));
    }

    [Fact]
    public async Task ExistingPartialDownloaderEntryPointStillWorks()
    {
        using var server = new TestServer(131072);
        using var files = new TestFiles();
        var part = new PartialDownloader(server.Url, files.Directory, "part.bin", 0, server.Data.Length - 1, true);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        part.DownloadPartCompleted += (_, _) => completion.TrySetResult(true);
        part.Start(request => request.Headers.Add("X-Download-Test", "partial"));

        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(server.Data, await File.ReadAllBytesAsync(part.FullPath));
        Assert.Contains("partial", server.Headers);
    }

    private static Task Completion(MultiThreadDownloader downloader)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        downloader.FileMergedComplete += (_, _) => completion.TrySetResult(true);
        downloader.DownloadFailed += error => completion.TrySetException(error);
        return completion.Task;
    }

    private sealed class TestFiles : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public string Output => Path.Combine(Directory, "output.bin");
        public TestFiles() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }

    private sealed class TestServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private int _requests;
        public byte[] Data { get; }
        public string Url { get; }
        public bool RangeAllowed { get; set; } = true;
        public bool IgnoreRangeAfterProbe { get; set; }
        public bool SlowFirstRange { get; set; }
        public bool SlowAll { get; set; }
        public bool UnknownLength { get; set; }
        public bool CompressWhenAccepted { get; set; }
        public string RedirectTo { get; set; }
        public ConcurrentQueue<string> Ranges { get; } = new();
        public ConcurrentQueue<string> Headers { get; } = new();
        public ConcurrentQueue<(string Host, string Header)> RequestHeaders { get; } = new();
        public ConcurrentQueue<string> IfRanges { get; } = new();
        public ConcurrentQueue<string> Encodings { get; } = new();

        public TestServer(int size)
        {
            Data = new byte[size];
            new Random(1234).NextBytes(Data);
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Prefixes.Add(Url.Replace("127.0.0.1", "localhost"));
            _listener.Start();
            _ = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    _ = RespondAsync(context);
                }
            }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            try
            {
                int number = Interlocked.Increment(ref _requests);
                string range = context.Request.Headers["Range"];
                Ranges.Enqueue(range ?? "");
                Headers.Enqueue(context.Request.Headers["X-Download-Test"] ?? "");
                RequestHeaders.Enqueue((context.Request.Url.Host, context.Request.Headers[HttpRequestHeader.Authorization.ToString()] ?? ""));
                IfRanges.Enqueue(context.Request.Headers["If-Range"] ?? "");
                string encoding = context.Request.Headers["Accept-Encoding"] ?? "";
                Encodings.Enqueue(encoding);
                if (RedirectTo != null && context.Request.Url.Host == "127.0.0.1")
                {
                    context.Response.StatusCode = 302;
                    context.Response.RedirectLocation = RedirectTo;
                    context.Response.Close();
                    return;
                }

                context.Response.AddHeader("ETag", "\"test-version\"");
                int start = 0;
                int end = Data.Length - 1;
                byte[] data = Data;
                if (Data.Length == 0 && range != null)
                {
                    context.Response.StatusCode = 416;
                    context.Response.AddHeader("Content-Range", "bytes */0");
                    context.Response.Close();
                    return;
                }
                if (RangeAllowed && range != null && !(IgnoreRangeAfterProbe && number > 1))
                {
                    var bounds = range["bytes=".Length..].Split('-');
                    start = int.Parse(bounds[0]);
                    end = string.IsNullOrEmpty(bounds[1]) ? end : int.Parse(bounds[1]);
                    context.Response.StatusCode = 206;
                    context.Response.AddHeader("Content-Range", $"bytes {start}-{end}/{Data.Length}");
                }
                else if (CompressWhenAccepted && encoding.Contains("gzip"))
                {
                    using var compressed = new MemoryStream();
                    await using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true))
                    {
                        await gzip.WriteAsync(Data, 0, Data.Length);
                    }

                    data = compressed.ToArray();
                    end = data.Length - 1;
                    context.Response.AddHeader("Content-Encoding", "gzip");
                }
                if (UnknownLength && context.Response.StatusCode == 200)
                    context.Response.SendChunked = true;
                else
                    context.Response.ContentLength64 = end - start + 1;
                int position = start;
                while (position <= end)
                {
                    int count = Math.Min(8192, end - position + 1);
                    await context.Response.OutputStream.WriteAsync(data, position, count);
                    position += count;
                    if (SlowAll || (SlowFirstRange && start == 0 && end > 0))
                        await Task.Delay(3);
                }
                context.Response.Close();
            }
            catch (IOException) { }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => _listener.Close();
    }
}
