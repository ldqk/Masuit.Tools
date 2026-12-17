using System.Net.Mime;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace Masuit.Tools.AspNetCore.ModelBinder;

public sealed class BodyOrDefaultBinderMiddleware(RequestDelegate next, ILogger<BodyOrDefaultBinderMiddleware> logger)
{
    public Task Invoke(HttpContext context)
    {
        var contentType = context.Request.ContentType;
        string mediaType;
        var charSet = "utf-8";
        if (string.IsNullOrWhiteSpace(contentType))
        {
            //表单提交
            mediaType = "application/x-www-form-urlencoded";
        }
        else
        {
            try
            {
                var type = new ContentType(contentType);
                if (!string.IsNullOrWhiteSpace(type.CharSet))
                {
                    charSet = type.CharSet;
                }

                mediaType = type.MediaType.ToLower();
            }
            catch (Exception e)
            {
                logger.LogWarning("Parsing request content type failed ({ExceptionType}).", e.GetType().Name);
                mediaType = "multipart/form-data";
            }
        }

        var encoding = Encoding.GetEncoding(charSet);
        if (mediaType == "application/x-www-form-urlencoded")
        {
            //普通表单提交
        }
        else if (mediaType == "multipart/form-data")
        {
            //带有文件的表单提交
        }
        else if (mediaType == "application/json")
        {
            var body = context.GetBodyString(encoding)?.Trim();
            if (string.IsNullOrWhiteSpace(body))
            {
                return next(context);
            }

            if (!(body.StartsWith("{") && body.EndsWith("}")))
            {
                return next(context);
            }

            try
            {
                context.Items.AddOrUpdate("BodyOrDefaultModelBinder@JsonBody", _ => JObject.Parse(body), (_, _) => JObject.Parse(body));
                return next(context);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Parsing JSON request body failed ({ExceptionType}).", ex.GetType().Name);
                return next(context);
            }
        }
        else if (mediaType == "application/xml")
        {
            var body = context.GetBodyString(encoding)?.Trim();
            if (string.IsNullOrWhiteSpace(body))
            {
                return next(context);
            }

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using var stringReader = new StringReader(body);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                var document = XDocument.Load(xmlReader);
                context.Items.AddOrUpdate("BodyOrDefaultModelBinder@XmlBody", _ => document, (_, _) => document);
                return next(context);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Parsing XML request body failed ({ExceptionType}).", ex.GetType().Name);
                return next(context);
            }
        }

        return next(context);
    }
}