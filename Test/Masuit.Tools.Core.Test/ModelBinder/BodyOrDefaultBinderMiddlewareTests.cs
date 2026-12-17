using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Masuit.Tools.AspNetCore.ModelBinder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Masuit.Tools.Core.Test.ModelBinder
{
    public class BodyOrDefaultBinderMiddlewareTests
    {
        [Fact]
        public async Task Invoke_XmlWithDtd_DoesNotAddParsedDocument()
        {
            const string body = "<!DOCTYPE r [<!ENTITY x \"expanded\">]><r>&x;</r>";
            var context = CreateContext(body);
            var nextInvoked = false;
            var middleware = new BodyOrDefaultBinderMiddleware(_ =>
            {
                nextInvoked = true;
                return Task.CompletedTask;
            }, NullLogger<BodyOrDefaultBinderMiddleware>.Instance);

            await middleware.Invoke(context);

            Assert.True(nextInvoked);
            Assert.False(context.Items.ContainsKey("BodyOrDefaultModelBinder@XmlBody"));
        }

        [Fact]
        public async Task Invoke_XmlWithoutDtd_AddsParsedDocument()
        {
            var context = CreateContext("<r>x</r>");
            var middleware = new BodyOrDefaultBinderMiddleware(_ => Task.CompletedTask, NullLogger<BodyOrDefaultBinderMiddleware>.Instance);

            await middleware.Invoke(context);

            var document = Assert.IsType<XDocument>(context.Items["BodyOrDefaultModelBinder@XmlBody"]);
            Assert.Equal("x", document.Root!.Value);
        }

        private static DefaultHttpContext CreateContext(string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var context = new DefaultHttpContext();
            context.Request.ContentType = "application/xml";
            context.Request.ContentLength = bytes.Length;
            context.Request.Body = new MemoryStream(bytes);
            return context;
        }
    }
}
