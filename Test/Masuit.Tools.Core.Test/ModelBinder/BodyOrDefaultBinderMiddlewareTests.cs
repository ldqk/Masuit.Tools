using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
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
        public async Task ComplexJsonBinding_RespectsBindingMetadataAndPropertyFilter()
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] =
                JObject.Parse("{\"Name\":\"guest\",\"IsAdmin\":true,\"Role\":\"admin\"}");
            using var services = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider();
            httpContext.RequestServices = services;
            var metadataProvider = services.GetRequiredService<IModelMetadataProvider>();
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.BodyOnly))! },
                new ModelStateDictionary());
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadataProvider.GetMetadataForType(typeof(ProtectedBindingModel)), null, "model");
            bindingContext.PropertyFilter = property => property.PropertyName == nameof(ProtectedBindingModel.Name);

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<ProtectedBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
            Assert.Null(model.Role);
        }

        [Fact]
        public async Task ComplexJsonBinding_HonorsDataMemberNamesAndBindingMetadata()
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Items["BodyOrDefaultModelBinder@JsonBody"] =
                JObject.Parse("{\"display_name\":\"guest\",\"is_admin\":true}");
            using var services = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider();
            httpContext.RequestServices = services;
            var metadataProvider = services.GetRequiredService<IModelMetadataProvider>();
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.BodyDataMember))! },
                new ModelStateDictionary());
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadataProvider.GetMetadataForType(typeof(DataMemberBindingModel)), null, "model");

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<DataMemberBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Name);
            Assert.False(model.IsAdmin);
        }

        [Fact]
        public async Task ComplexCookieBinding_RespectsNestedBindingMetadataAndPropertyFilter()
        {
            var httpContext = new DefaultHttpContext();
            var profileJson = "{\"Name\":\"guest\",\"IsAdmin\":true,\"Secret\":\"hidden\"}";
            var encodedProfile = System.Uri.EscapeDataString(profileJson);
            var encodedProfiles = System.Uri.EscapeDataString($"[{profileJson}]");
            var encodedProfileDictionary = System.Uri.EscapeDataString($"{{\"first\":{profileJson}}}");
            httpContext.Request.Headers.Cookie =
                $"Profile={encodedProfile};Profiles={encodedProfiles};ProfilesArray={encodedProfiles};ProfilesByName={encodedProfileDictionary}";
            using var services = new ServiceCollection().AddMvcCore().Services.BuildServiceProvider();
            httpContext.RequestServices = services;
            var metadataProvider = services.GetRequiredService<IModelMetadataProvider>();
            var actionContext = new ActionContext(
                httpContext,
                new RouteData(),
                new ControllerActionDescriptor { MethodInfo = typeof(BinderActions).GetMethod(nameof(BinderActions.CookieOnly))! },
                new ModelStateDictionary());
            var bindingContext = DefaultModelBindingContext.CreateBindingContext(
                actionContext, new CompositeValueProvider(), metadataProvider.GetMetadataForType(typeof(NestedBindingModel)), null, "model");
            bindingContext.PropertyFilter = property => property.PropertyName != nameof(NestedProfile.Secret);

            await new FromBodyOrDefaultModelBinder(NullLogger<FromBodyOrDefaultModelBinder>.Instance)
                .BindModelAsync(bindingContext);

            var model = Assert.IsType<NestedBindingModel>(bindingContext.Result.Model);
            Assert.Equal("guest", model.Profile.Name);
            Assert.False(model.Profile.IsAdmin);
            Assert.Null(model.Profile.Secret);
            Assert.Equal("guest", model.Profiles[0].Name);
            Assert.False(model.Profiles[0].IsAdmin);
            Assert.Null(model.Profiles[0].Secret);
            Assert.Equal("guest", model.ProfilesArray[0].Name);
            Assert.False(model.ProfilesArray[0].IsAdmin);
            Assert.Null(model.ProfilesArray[0].Secret);
            Assert.Equal("guest", model.ProfilesByName["first"].Name);
            Assert.False(model.ProfilesByName["first"].IsAdmin);
            Assert.Null(model.ProfilesByName["first"].Secret);
        }

        private sealed class BinderActions
        {
            public void RouteOnly([FromBodyOrDefault(BindType.Route)] BindingModel model)
            {
            }

            public void QueryOnly([FromBodyOrDefault(BindType.Query)] ProtectedBindingModel model)
            {
            }

            public void BodyOnly([FromBodyOrDefault(BindType.Body)] ProtectedBindingModel model)
            {
            }

            public void BodyDataMember([FromBodyOrDefault(BindType.Body)] DataMemberBindingModel model)
            {
            }

            public void CookieOnly([FromBodyOrDefault(BindType.Cookie)] NestedBindingModel model)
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

        private sealed class NestedBindingModel
        {
            public NestedProfile Profile { get; set; }

            public List<NestedProfile> Profiles { get; set; }

            public NestedProfile[] ProfilesArray { get; set; }

            public Dictionary<string, NestedProfile> ProfilesByName { get; set; }
        }

        [DataContract]
        private sealed class DataMemberBindingModel
        {
            [DataMember(Name = "display_name")]
            public string Name { get; set; }

            [DataMember(Name = "is_admin")]
            [BindNever]
            public bool IsAdmin { get; set; }
        }

        private sealed class NestedProfile
        {
            public string Name { get; set; }

            [BindNever]
            public bool IsAdmin { get; set; }

            public string Secret { get; set; }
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
    }
}
