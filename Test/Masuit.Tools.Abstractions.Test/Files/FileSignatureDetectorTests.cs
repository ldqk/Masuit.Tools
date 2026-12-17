using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Masuit.Tools.Files.FileDetector;
using Xunit;

namespace Masuit.Tools.Abstractions.Test.Files;

public class FileSignatureDetectorTests
{
    [Fact]
    public void AddDetector_ShouldAddDetector()
    {
        var detector = new TestDetector();
        FileSignatureDetector.AddDetector(detector);
        Assert.Contains(detector, FileSignatureDetector.Registered);
    }

    [Fact]
    public void AddDetector_Generic_ShouldAddDetector()
    {
        FileSignatureDetector.AddDetector<TestDetector>();
        Assert.Contains(FileSignatureDetector.Registered, d => d is TestDetector);
    }

    [Fact]
    public void DetectFiletype_ShouldDetectFiletypeFromFilepath()
    {
        var detector = new TestDetector();
        FileSignatureDetector.AddDetector(detector);

        var tempFile = Path.GetTempFileName();
        File.WriteAllText(tempFile, "Test content");

        var result = FileSignatureDetector.DetectFiletype(tempFile);
        Assert.IsType<TestDetector>(result);

        File.Delete(tempFile);
    }

    [Fact]
    public void DetectFiletype_ShouldDetectFiletypeFromFileInfo()
    {
        var detector = new TestDetector();
        FileSignatureDetector.AddDetector(detector);

        var tempFile = new FileInfo(Path.GetTempFileName());
        File.WriteAllText(tempFile.FullName, "Test content");

        var result = FileSignatureDetector.DetectFiletype(tempFile);
        Assert.IsType<TestDetector>(result);

        tempFile.Delete();
    }

    [Fact]
    public void DetectFiletype_ShouldDetectFiletypeFromStream()
    {
        var detector = new TestDetector();
        FileSignatureDetector.AddDetector(detector);

        using var stream = new MemoryStream();
        using var writer = new StreamWriter(stream);
        writer.Write("Test content");
        writer.Flush();
        stream.Position = 0;

        var result = FileSignatureDetector.DetectFiletype(stream);
        Assert.IsType<TestDetector>(result);
    }

    [Fact]
    public async Task TextDetector_ShouldClassifyConcurrentStreamsIndependently()
    {
        var detector = FileSignatureDetector.Registered.Single(d => d.Extension == "txt");
        using var firstReadCompleted = new ManualResetEventSlim();
        using var secondReadCompleted = new ManualResetEventSlim();
        var binaryContent = new byte[1027];
        Array.Fill(binaryContent, (byte)'A', 3, 1024);
        using var binaryStream = new CoordinatedMemoryStream(binaryContent, () =>
        {
            firstReadCompleted.Set();
            Assert.True(secondReadCompleted.Wait(TimeSpan.FromSeconds(5)));
        });
        using var textStream = new CoordinatedMemoryStream(new byte[] { 0xef, 0xbb, 0xbf, (byte)'B' }, () =>
        {
            Assert.True(firstReadCompleted.Wait(TimeSpan.FromSeconds(5)));
            secondReadCompleted.Set();
        });

        var binaryDetection = Task.Run(() => detector.Detect(binaryStream));
        Assert.True(firstReadCompleted.Wait(TimeSpan.FromSeconds(5)));
        var textDetection = Task.Run(() => detector.Detect(textStream));

        await Task.WhenAll(binaryDetection, textDetection);

        Assert.False(binaryDetection.Result);
        Assert.True(textDetection.Result);
    }

    private class TestDetector : IDetector
    {
        public string Precondition => "Test";
        public string Extension => ".test";
        public string MimeType => "application/test";
        public List<FormatCategory> FormatCategories => new List<FormatCategory> { FormatCategory.Document };

        public bool Detect(Stream stream)
        {
            var reader = new StreamReader(stream);
            var content = reader.ReadToEnd();
            return content.Contains("Test content");
        }
    }

    private sealed class CoordinatedMemoryStream : MemoryStream
    {
        private readonly Action _afterFirstRead;
        private bool _hasRead;

        public CoordinatedMemoryStream(byte[] buffer, Action afterFirstRead) : base(buffer)
        {
            _afterFirstRead = afterFirstRead;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            if (!_hasRead)
            {
                _hasRead = true;
                _afterFirstRead();
            }

            return read;
        }
    }
}