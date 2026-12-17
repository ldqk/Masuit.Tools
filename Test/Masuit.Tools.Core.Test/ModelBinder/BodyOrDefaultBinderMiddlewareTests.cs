using System.Collections.Generic;
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Masuit.Tools.AspNetCore.ModelBinder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Masuit.Tools.Html;
using Newtonsoft.Json.Linq;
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

        [Fact]
        public async Task Invoke_JsonWithOversizedContentLength_UsesBoundedBuffer()
        {
            var context = CreateContext("{}", "application/json", int.MaxValue);
            var middleware = new BodyOrDefaultBinderMiddleware(_ => Task.CompletedTask, NullLogger<BodyOrDefaultBinderMiddleware>.Instance);

            await middleware.Invoke(context);

            Assert.IsType<JObject>(context.Items["BodyOrDefaultModelBinder@JsonBody"]);
        }

        [Fact]
        public async Task Invoke_JsonReadsBodyAsynchronouslyAndRestoresItForNextMiddleware()
        {
            var bodyStream = new DelayedReadStream(Encoding.UTF8.GetBytes("{}"));
            var context = CreateContext("{}", "application/json");
            context.Request.Body = bodyStream;
            string downstreamBody = null;
            var middleware = new BodyOrDefaultBinderMiddleware(async httpContext =>
            {
                using var reader = new StreamReader(httpContext.Request.Body, Encoding.UTF8, true, 4096, true);
                downstreamBody = await reader.ReadToEndAsync();
            }, NullLogger<BodyOrDefaultBinderMiddleware>.Instance);
            var invocation = Task.Factory.StartNew(() => middleware.Invoke(context));

            Task middlewareTask;
            try
            {
                await bodyStream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                middlewareTask = await invocation.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(middlewareTask.IsCompleted);
            }
            finally
            {
                bodyStream.ContinueReading();
            }

            await middlewareTask;

            Assert.Equal("{}", downstreamBody);
            Assert.IsType<JObject>(context.Items["BodyOrDefaultModelBinder@JsonBody"]);
        }

        [Fact]
        public async Task ComplexBinding_UsesOnlyConfiguredRequestSource()
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.QueryString = new QueryString("?Name=query-value");
            var routeData = new RouteData();
            routeData.Values["Name"] = "route-value";
            var actionContext = new ActionContext(
                httpContext,
                routeData,
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.RouteOnly))! },
                new ModelStateDictionary());
            var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(BindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<BindingModel>(bindingContext.Result.Model);
            Assert.Equal("route-value", model.Name);
        }

        [Fact]
        public async Task ComplexBinding_DoesNotBindFromUnconfiguredQuerySource()
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.QueryString = new QueryString("?Name=query-value");
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.RouteOnly))! },
                new ModelStateDictionary());
            var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(BindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            Assert.False(bindingContext.Result.IsModelSet);
        }

        [Fact]
        public async Task ComplexBinding_RespectsBindingMetadataAndPublicSetters()
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.QueryString = new QueryString("?Name=guest&IsAdmin=true&PrivateSetter=attacker&Role=admin");
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.QueryOnly))! },
                new ModelStateDictionary());
            using var services = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider();
            var metadata = services.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(ProtectedBindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");
            bindingContext.PropertyFilter = property => property.PropertyName == nameof(ProtectedBindingModel.Name);

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<ProtectedBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
            Assert.Equal("unchanged", model.PrivateSetter);
            Assert.Null(model.Role);
        }

        [Fact]
        public async Task ComplexBinding_UsesConfiguredJsonSerializerForBody()
        {
            const string html = "<div><script>alert(1)</script><p>Safe</p></div>";
            var httpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider()
            };
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] = JObject.FromObject(new { Content = html });
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.BodyOnly))! },
                new ModelStateDictionary());
            var metadata = httpContext.RequestServices.GetRequiredService<IModelMetadataProvider>()
                .GetMetadataForType(typeof(SanitizedBindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<SanitizedBindingModel>(bindingContext.Result.Model);
            Assert.Equal(html.HtmlSanitizerStandard(), model.Content);
            Assert.DoesNotContain("<script", model.Content);
        }

        [Fact]
        public async Task ComplexBinding_RespectsBindingMetadataAndPropertyFilterForJsonBody()
        {
            var httpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider()
            };
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] = JObject.FromObject(new
            {
                model = new { Name = "guest", Role = "admin", IsAdmin = true }
            });
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.ProtectedBodyOnly))! },
                new ModelStateDictionary());
            var metadata = httpContext.RequestServices.GetRequiredService<IModelMetadataProvider>()
                .GetMetadataForType(typeof(ProtectedBindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");
            bindingContext.PropertyFilter = property => property.PropertyName == nameof(ProtectedBindingModel.Name);

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<ProtectedBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
            Assert.Null(model.Role);
        }

        [Fact]
        public async Task ComplexBinding_RespectsBindNeverForJsonBody()
        {
            var httpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider()
            };
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] = JObject.FromObject(new { Name = "guest", Role = "admin", IsAdmin = true });
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.ProtectedBodyOnly))! },
                new ModelStateDictionary());
            var metadata = httpContext.RequestServices.GetRequiredService<IModelMetadataProvider>()
                .GetMetadataForType(typeof(ProtectedBindingModel));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<ProtectedBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
            Assert.Equal("admin", model.Role);
        }

        [Fact]
        public async Task ComplexBinding_RespectsBindingMetadataForJsonCollectionElements()
        {
            var httpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider()
            };
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] = JObject.FromObject(new
            {
                model = new[] { new { Name = "guest", Role = "admin", IsAdmin = true } }
            });
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.ProtectedCollectionBodyOnly))! },
                new ModelStateDictionary());
            var metadata = httpContext.RequestServices.GetRequiredService<IModelMetadataProvider>()
                .GetMetadataForType(typeof(List<ProtectedBindingModel>));
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadata, null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var models = Assert.IsType<List<ProtectedBindingModel>>(bindingContext.Result.Model);
            var model = Assert.Single(models);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
            Assert.Equal("admin", model.Role);
        }

        private sealed class BinderActions
        {
            public void RouteOnly([FromBodyOrDefault(BindType.Route)] BindingModel model)
            {
            }

            public void QueryOnly([FromBodyOrDefault(BindType.Query)] ProtectedBindingModel model)
            {
            }

            public void BodyOnly([FromBodyOrDefault(BindType.Body)] SanitizedBindingModel model)
            {
            }

            public void ProtectedBodyOnly([FromBodyOrDefault(BindType.Body)] ProtectedBindingModel model)
            {
            }

            public void ProtectedCollectionBodyOnly([FromBodyOrDefault(BindType.Body)] List<ProtectedBindingModel> model)
            {
            }
        }

        private sealed class BindingModel
        {
            public string Name { get; set; }
        }

        private sealed class ProtectedBindingModel
        {
            public string Name { get; set; }

            public string Role { get; set; }

            [BindNever]
            public bool IsAdmin { get; set; }

            public string PrivateSetter { get; private set; } = "unchanged";
        }

        private sealed class SanitizedBindingModel
        {
            public SanitizedBindingModel()
            {
            }

            [HtmlSanitize]
            public string Content { get; set; }
        }

        private static DefaultHttpContext CreateContext(string body, string contentType = "application/xml", long? contentLength = null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var context = new DefaultHttpContext();
            context.Request.ContentType = contentType;
            context.Request.ContentLength = contentLength ?? bytes.Length;
            context.Request.Body = new MemoryStream(bytes);
            return context;
        }

        private sealed class DelayedReadStream : Stream
        {
            private readonly byte[] content;
            private readonly TaskCompletionSource<bool> continueReading = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private int position;

            public DelayedReadStream(byte[] content)
            {
                this.content = content;
            }

            public TaskCompletionSource<bool> ReadStarted { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public void ContinueReading()
            {
                continueReading.TrySetResult(true);
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (position == 0)
                {
                    ReadStarted.TrySetResult(true);
                    await continueReading.Task.WaitAsync(cancellationToken);
                }

                var bytesToCopy = Math.Min(count, content.Length - position);
                Array.Copy(content, position, buffer, offset, bytesToCopy);
                position += bytesToCopy;
                return bytesToCopy;
            }
        }
    }
}
