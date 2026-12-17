using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Masuit.Tools.Mime;

namespace Masuit.Tools.Files.FileDetector.Detectors;

[FormatCategory(FormatCategory.Document)]
internal sealed class TextDetector : IDetector
{
    private static readonly Encoding[] Utf8Encodings = { Encoding.UTF8 };
    private static readonly Encoding[] Utf16Encodings = { Encoding.Unicode };
    private static readonly Encoding[] Utf16BeEncodings = { Encoding.BigEndianUnicode };
    private static readonly Encoding[] Utf32Encodings = { Encoding.GetEncoding("utf-32") };

    private static readonly Encoding[] OtherwiseEncodings = {
        Encoding.GetEncoding ( "ascii" ),
        Encoding.UTF8,
        Encoding.GetEncoding ( "utf-32" ),
        Encoding.Unicode,
        Encoding.BigEndianUnicode,
        Encoding.ASCII, 
    };

    public string Extension => "txt";

    public string Precondition => null;

    public string MimeType => new MimeMapper().GetMimeFromExtension("." + Extension);

    public List<FormatCategory> FormatCategories => GetType().GetCustomAttributes<FormatCategoryAttribute>().Select(a => a.Category).ToList();

    public bool Detect(Stream stream)
    {
        var signatureBuffer = new byte[4];
        var textBuffer = new char[4096];
        var readBuffer = new byte[4096];
        var encodingBuffer = new byte[4096];

        _ = stream.Read(signatureBuffer, 0, signatureBuffer.Length);
        stream.Seek(0, SeekOrigin.Begin);

        Encoding[] encodings;

        if (signatureBuffer[0] == 0xef && signatureBuffer[1] == 0xbb && signatureBuffer[2] == 0xbf)
        {
            encodings = Utf8Encodings;
            stream.Position = 3;
        }
        else if (signatureBuffer[0] == 0xfe && signatureBuffer[1] == 0xff)
        {
            encodings = Utf16Encodings;
            stream.Position = 2;
        }
        else if (signatureBuffer[0] == 0xff && signatureBuffer[1] == 0xfe)
        {
            encodings = Utf16BeEncodings;
            stream.Position = 2;
        }
        else if (signatureBuffer[0] == 0 && signatureBuffer[1] == 0 && signatureBuffer[2] == 0xfe && signatureBuffer[3] == 0xff)
        {
            encodings = Utf32Encodings;
            stream.Position = 4;
        }
        else
        {
            encodings = OtherwiseEncodings;
            stream.Position = 0;
        }

        int readed = stream.Read(readBuffer, 0, /*2048*/1024);

        foreach (var encoding in encodings)
        {
            for (int count = readed; count >= (readed - 16); --count)
            {
                bool succeed = true;
                int texted = encoding.GetChars(readBuffer, 0, count, textBuffer, 0);
                for (int i = 0; i < texted; ++i)
                {
                    char ch = textBuffer[i];
                    if ((char.IsControl(ch) && ch != '\r' && ch != '\n' && ch != '\t') || ch == '\0')
                    {
                        succeed = false;
                        break;
                    }
                }

                _ = encoding.GetBytes(textBuffer, 0, texted, encodingBuffer, 0);
                if (succeed/* && readed == byted*/ )
                {
                    for (int i = 0; i < count; ++i)
                    {
                        if (readBuffer[i] != encodingBuffer[i])
                        {
                            succeed = false;
                            break;
                        }
                    }
                }
                else
                {
                    continue;
                }

                if (succeed)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public override string ToString() => "Text File Detector";
}
