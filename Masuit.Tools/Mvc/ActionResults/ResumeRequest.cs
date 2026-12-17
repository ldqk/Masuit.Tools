using Masuit.Tools.Mvc.Internal;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web;

namespace Masuit.Tools.Mvc.ActionResults
{
    public class ResumeRequest
    {
        private const int MaxRangeCount = 16;
        private const int MaxRangeHeaderLength = 1024;

        public string FileName { get; set; }
        public string ContentType { get; set; }
        public ByteRange[] Ranges { get; set; }

        public bool IsRangeRequest => (Ranges != null && Ranges.Length > 0);

        public bool IsMultipartRequest => (Ranges != null && Ranges.Length > 1);

        public ResumeRequest(HttpContextBase context, long contentLength)
        {
            var request = context.Request;
            ContentType = request.ContentType;

            if (!string.IsNullOrEmpty(request.FilePath))
            {
                FileName = VirtualPathUtility.GetFileName(request.FilePath);
            }

            ParseRequestHeaderRanges(context, contentLength);
        }


        protected virtual void ParseRequestHeaderRanges(HttpContextBase context, long contentSize)
        {
            var request = context.Request;
            string rangeHeader = request.Headers[HttpWorkerRequest.GetKnownRequestHeaderName(HttpWorkerRequest.HeaderRange)];

            if (string.IsNullOrEmpty(rangeHeader))
            {
                return;
            }

            if (contentSize <= 0 || rangeHeader.Length > MaxRangeHeaderLength)
            {
                return;
            }

            rangeHeader = rangeHeader.Trim();
            if (!rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string[] ranges = rangeHeader.Substring("bytes=".Length).Split(',');
            if (ranges.Length > MaxRangeCount)
            {
                return;
            }

            var parsedRanges = new List<ByteRange>(ranges.Length);
            foreach (string range in ranges)
            {
                string currentRange = range.Trim();
                int separator = currentRange.IndexOf('-');
                if (separator < 0 || separator != currentRange.LastIndexOf('-'))
                {
                    return;
                }

                string rangeStart = currentRange.Substring(0, separator);
                string rangeEnd = currentRange.Substring(separator + 1);
                long start;
                long end;

                if (rangeStart.Length == 0)
                {
                    if (!long.TryParse(rangeEnd, NumberStyles.None, CultureInfo.InvariantCulture, out long suffixLength) ||
                        suffixLength == 0)
                    {
                        return;
                    }

                    start = suffixLength >= contentSize ? 0 : contentSize - suffixLength;
                    end = contentSize - 1;
                }
                else
                {
                    if (!long.TryParse(rangeStart, NumberStyles.None, CultureInfo.InvariantCulture, out start) ||
                        start >= contentSize)
                    {
                        return;
                    }

                    if (rangeEnd.Length == 0)
                    {
                        end = contentSize - 1;
                    }
                    else if (!long.TryParse(rangeEnd, NumberStyles.None, CultureInfo.InvariantCulture, out end) || start > end)
                    {
                        return;
                    }
                    else if (end >= contentSize)
                    {
                        end = contentSize - 1;
                    }
                }

                var parsedRange = new ByteRange { Start = start, End = end };
                foreach (ByteRange existingRange in parsedRanges)
                {
                    if (parsedRange.Start <= existingRange.End && existingRange.Start <= parsedRange.End)
                    {
                        return;
                    }
                }

                parsedRanges.Add(parsedRange);
            }

            Ranges = parsedRanges.ToArray();
        }
    }
}