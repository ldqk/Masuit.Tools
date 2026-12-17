using System.Collections;
using System.Net.Mime;
using System.Reflection;
using System.Xml.Linq;
using Masuit.Tools.Extension.Object;
using Masuit.Tools.Systems;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Masuit.Tools.AspNetCore.ModelBinder;

public class FromBodyOrDefaultModelBinder(ILogger<FromBodyOrDefaultModelBinder> logger) : IModelBinder
{
    private static readonly List<BindType> BindTypes =
    [
        BindType.Query,
        BindType.Body,
        BindType.Header,
        BindType.Form,
        BindType.Cookie,
        BindType.Route
    ];

    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var context = bindingContext.HttpContext;
        var attr = bindingContext.GetAttribute<FromBodyOrDefaultAttribute>();
        var field = attr?.FieldName ?? bindingContext.FieldName;
        var modelType = bindingContext.ModelType;
        object value = null;
        Exception exception = null;
        if (attr != null)
        {
            if (modelType.IsSimpleType() || modelType.IsSimpleArrayType() || modelType.IsSimpleListType())
            {
                if (attr.Type == BindType.Default)
                {
                    foreach (var type in BindTypes)
                    {
                        value = GetBindingValue(bindingContext, type, field, modelType);
                        if (value != null)
                        {
                            break;
                        }
                    }
                }
                else
                {
                    foreach (var type in attr.Type.Split())
                    {
                        value = GetBindingValue(bindingContext, type, field, modelType);
                        if (value != null)
                        {
                            break;
                        }
                    }
                }
            }
            else
            {
                var bindingTypes = attr.Type == BindType.Default
                    ? BindTypes
                    : BindTypes.Where(type => (attr.Type & type) == type).ToList();
                if (attr.Type != BindType.Default && (attr.Type & BindType.Services) == BindType.Services)
                {
                    bindingTypes.Add(BindType.Services);
                }

                if (bindingTypes.Contains(BindType.Body) &&
                    bindingContext.HttpContext.Items.TryGetValue("BodyOrDefaultModelBinder@JsonBody", out var obj) &&
                    obj is JObject json)
                {
                    if (modelType.IsArray || modelType.IsGenericType && modelType.GenericTypeArguments.Length == 1)
                    {
                        if (json.TryGetValue(field, StringComparison.OrdinalIgnoreCase, out var jtoken))
                        {
                            if (jtoken.Type is JTokenType.String)
                            {
                                jtoken.Value<string>().TryConvertTo(modelType, out value);
                            }
                            else
                            {
                                value = DeserializeJsonToken(FilterJsonToken(jtoken, modelType, bindingContext), modelType, context.RequestServices);
                            }
                        }
                        else
                        {
                            logger.LogWarning("BodyOrDefaultModelBinder could not find request field {FieldName}.", field);
                        }
                    }
                    else
                    {
                        // 可能是 字典或者实体 类型,尝试将modeltype 当初整个请求参数对象
                        try
                        {
                            if (json.TryGetValue(field, StringComparison.OrdinalIgnoreCase, out var jtoken))
                            {
                                if (jtoken.Type is JTokenType.String)
                                {
                                    jtoken.Value<string>().TryConvertTo(modelType, out value);
                                }
                                else
                                {
                                    value = DeserializeJsonToken(FilterJsonToken(jtoken, modelType, bindingContext), modelType, context.RequestServices);
                                }
                            }
                            else
                            {
                                value = DeserializeJsonToken(FilterJsonToken(json, modelType, bindingContext), modelType, context.RequestServices);
                            }
                        }
                        catch (Exception e)
                        {
                            logger.LogError("Failed to deserialize JSON for model type {ModelType} ({ExceptionType}).", modelType.Name, e.GetType().Name);
                            exception = e;
                        }
                    }
                }

                if (value == null)
                {
                    var requestData = GetRequestData(bindingContext, modelType, bindingTypes);
                    if (requestData != null)
                    {
                        var instance = Activator.CreateInstance(modelType);
                        var hasValue = false;
                        foreach (var item in requestData)
                        {
                            if (!TryGetRequestValue(item, out var key, out var itemValue) ||
                                !IsPropertyBindingAllowed(bindingContext, modelType, key))
                            {
                                continue;
                            }

                            var property = modelType.GetProperty(key, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance);
                            property.SetValue(instance, itemValue.ConvertObject(property.PropertyType));
                            hasValue = true;
                        }

                        if (hasValue)
                        {
                            value = instance;
                        }
                    }

                    if (value == null && bindingTypes.Contains(BindType.Services))
                    {
                        value = context.RequestServices.GetService(modelType);
                    }
                }
            }

            if (value == null && attr.DefaultValue != null)
            {
                value = attr.DefaultValue.ChangeType(modelType);
            }
        }

        if (value != null)
        {
            bindingContext.Result = ModelBindingResult.Success(value);
        }

        if (exception != null)
        {
            throw exception;
        }

        return Task.CompletedTask;
    }

    private static object DeserializeJsonToken(JToken token, Type modelType, IServiceProvider requestServices)
    {
        var settings = GetNewtonsoftJsonSettings(requestServices) ?? JsonConvert.DefaultSettings?.Invoke();
        if (settings != null)
        {
            return token.ToObject(modelType, JsonSerializer.Create(settings));
        }

        var options = requestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        return System.Text.Json.JsonSerializer.Deserialize(token.ToString(Formatting.None), modelType, options);
    }

    private static JToken FilterJsonToken(JToken token, Type modelType, ModelBindingContext bindingContext)
    {
        var metadataProvider = bindingContext.HttpContext.RequestServices.GetRequiredService<IModelMetadataProvider>();
        return FilterJsonToken(token, modelType, bindingContext.PropertyFilter, metadataProvider);
    }

    private static JToken FilterJsonToken(JToken token, Type modelType, Func<ModelMetadata, bool> propertyFilter, IModelMetadataProvider metadataProvider)
    {
        if (typeof(JToken).IsAssignableFrom(modelType) || modelType == typeof(object) || typeof(IDictionary).IsAssignableFrom(modelType))
        {
            return token.DeepClone();
        }

        var dictionaryValueType = GetDictionaryValueType(modelType);
        if (token is JObject jsonObject)
        {
            if (dictionaryValueType == null)
            {
                var metadata = metadataProvider.GetMetadataForType(modelType);
                var filteredObject = (JObject)jsonObject.DeepClone();
                foreach (var property in filteredObject.Properties().ToList())
                {
                    if (!IsPropertyBindingAllowed(metadata, propertyFilter, modelType, property.Name))
                    {
                        property.Remove();
                        continue;
                    }

                    var propertyMetadata = metadata.Properties.First(candidate =>
                        string.Equals(candidate.PropertyName, property.Name, StringComparison.OrdinalIgnoreCase));
                    property.Value = FilterJsonToken(property.Value, propertyMetadata.ModelType, propertyFilter, metadataProvider);
                }

                return filteredObject;
            }

            var filteredDictionary = (JObject)jsonObject.DeepClone();
            foreach (var property in filteredDictionary.Properties())
            {
                property.Value = FilterJsonToken(property.Value, dictionaryValueType, propertyFilter, metadataProvider);
            }

            return filteredDictionary;
        }

        if (token is JArray jsonArray && GetCollectionElementType(modelType) is { } elementType)
        {
            var filteredArray = (JArray)jsonArray.DeepClone();
            for (var index = 0; index < filteredArray.Count; index++)
            {
                filteredArray[index] = FilterJsonToken(filteredArray[index], elementType, propertyFilter, metadataProvider);
            }

            return filteredArray;
        }

        return token.DeepClone();
    }

    private static Type GetDictionaryValueType(Type modelType)
    {
        var dictionaryType = modelType.GetInterfaces().Append(modelType).FirstOrDefault(type =>
            type.IsGenericType &&
            (type.GetGenericTypeDefinition() == typeof(IDictionary<,>) ||
             type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));
        return dictionaryType?.GenericTypeArguments[1];
    }

    private static Type GetCollectionElementType(Type modelType)
    {
        if (modelType.IsArray)
        {
            return modelType.GetElementType();
        }

        return modelType.GetInterfaces().Append(modelType)
            .FirstOrDefault(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GenericTypeArguments[0];
    }

    private static JsonSerializerSettings GetNewtonsoftJsonSettings(IServiceProvider requestServices)
    {
        var optionsType = Type.GetType("Microsoft.AspNetCore.Mvc.MvcNewtonsoftJsonOptions, Microsoft.AspNetCore.Mvc.NewtonsoftJson", false);
        if (optionsType == null)
        {
            return null;
        }

        var optionsServiceType = typeof(IOptions<>).MakeGenericType(optionsType);
        var options = requestServices.GetService(optionsServiceType);
        if (options == null)
        {
            return null;
        }

        return optionsType.GetProperty("SerializerSettings")?.GetValue(options) as JsonSerializerSettings;
    }

    private static IEnumerable GetRequestData(ModelBindingContext bindingContext, Type modelType, List<BindType> bindingTypes)
    {
        var request = bindingContext.HttpContext.Request;
        var candidates = new List<IEnumerable>();
        if (bindingTypes.Contains(BindType.Query)) candidates.Add(request.Query);
        if (bindingTypes.Contains(BindType.Header)) candidates.Add(request.Headers);
        if (bindingTypes.Contains(BindType.Cookie)) candidates.Add(request.Cookies);
        if (bindingTypes.Contains(BindType.Route)) candidates.Add(bindingContext.ActionContext.RouteData.Values);
        if (bindingTypes.Contains(BindType.Form) && request.HasFormContentType) candidates.Add(request.Form);

        return candidates
            .Select(data => (Data: data, MatchCount: CountBindableProperties(data, bindingContext, modelType)))
            .OrderByDescending(candidate => candidate.MatchCount)
            .FirstOrDefault(candidate => candidate.MatchCount > 0)
            .Data;
    }

    private static int CountBindableProperties(IEnumerable requestData, ModelBindingContext bindingContext, Type modelType)
    {
        var count = 0;
        foreach (var item in requestData)
        {
            if (TryGetRequestValue(item, out var key, out _) &&
                IsPropertyBindingAllowed(bindingContext, modelType, key))
            {
                count++;
            }
        }

        return count;
    }

    private static bool TryGetRequestValue(object item, out string key, out object value)
    {
        switch (item)
        {
            case KeyValuePair<string, StringValues> stringValue:
                key = stringValue.Key;
                value = stringValue.Value;
                return true;
            case KeyValuePair<string, string> stringPair:
                key = stringPair.Key;
                value = stringPair.Value;
                return true;
            case KeyValuePair<string, object> objectPair:
                key = objectPair.Key;
                value = objectPair.Value;
                return true;
            default:
                key = null;
                value = null;
                return false;
        }
    }

    private static bool IsPropertyBindingAllowed(ModelBindingContext bindingContext, Type modelType, string key)
    {
        return IsPropertyBindingAllowed(bindingContext.ModelMetadata, bindingContext.PropertyFilter, modelType, key);
    }

    private static bool IsPropertyBindingAllowed(ModelMetadata metadata, Func<ModelMetadata, bool> propertyFilter, Type modelType, string key)
    {
        var propertyMetadata = metadata.Properties.FirstOrDefault(property =>
            string.Equals(property.PropertyName, key, StringComparison.OrdinalIgnoreCase));
        if (propertyMetadata is not { IsBindingAllowed: true, IsReadOnly: false } ||
            propertyFilter?.Invoke(propertyMetadata) == false)
        {
            return false;
        }

        return modelType.GetProperty(key, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod() != null;
    }

    /// <summary>
    /// 获取要绑定的值
    /// </summary>
    /// <param name="bindingContext"></param>
    /// <param name="bindType"></param>
    /// <param name="fieldName"></param>
    /// <param name="modelType"></param>
    private object GetBindingValue(ModelBindingContext bindingContext, BindType bindType, string fieldName, Type modelType)
    {
        var context = bindingContext.HttpContext;
        var mediaType = string.Empty;
        if (!string.IsNullOrWhiteSpace(context.Request.ContentType))
        {
            try
            {
                var contentType = new ContentType(context.Request.ContentType);
                mediaType = contentType.MediaType.ToLower();
            }
            catch (Exception ex)
            {
                logger.LogWarning("Parsing request content type failed ({ExceptionType}).", ex.GetType().Name);
                mediaType = "multipart/form-data";
            }
        }

        object targetValue = null;
        switch (bindType)
        {
            case BindType.Body:
                switch (mediaType)
                {
                    case "application/json":
                        {
                            if (bindingContext.HttpContext.Items.TryGetValue("BodyOrDefaultModelBinder@JsonBody", out var obj) && obj is JObject json && json.TryGetValue(fieldName, StringComparison.OrdinalIgnoreCase, out var values))
                            {
                                targetValue = values.ConvertObject(modelType);
                            }
                        }

                        break;

                    case "application/xml":
                        {
                            if (bindingContext.HttpContext.Items.TryGetValue("BodyOrDefaultModelBinder@XmlBody", out var obj) && obj is XDocument xml)
                            {
                                var xmlElt = xml.Element(fieldName);
                                if (xmlElt != null)
                                {
                                    targetValue = xmlElt.Value.ConvertObject(modelType);
                                }
                            }

                            break;
                        }
                }

                break;

            case BindType.Query:
                {
                    if (context.Request.Query is { Count: > 0 } && context.Request.Query.TryGetValue(fieldName, out var values))
                    {
                        targetValue = values.ConvertObject(modelType);
                    }
                }

                break;

            case BindType.Form:
                {
                    if (context.Request is { HasFormContentType: true, Form.Count: > 0 } && context.Request.Form.TryGetValue(fieldName, out var values))
                    {
                        targetValue = values.ConvertObject(modelType);
                    }
                }

                break;

            case BindType.Header:
                {
                    if (context.Request.Headers is { Count: > 0 } && context.Request.Headers.TryGetValue(fieldName, out var values))
                    {
                        targetValue = values.ConvertObject(modelType);
                    }
                }

                break;

            case BindType.Cookie:
                {
                    if (context.Request.Cookies is { Count: > 0 } && context.Request.Cookies.TryGetValue(fieldName, out var values))
                    {
                        targetValue = values.ConvertObject(modelType);
                    }
                }

                break;

            case BindType.Route:
                {
                    if (bindingContext.ActionContext.RouteData.Values is { Count: > 0 } && bindingContext.ActionContext.RouteData.Values.TryGetValue(fieldName, out var values))
                    {
                        targetValue = values.ConvertObject(modelType);
                    }
                }

                break;

            case BindType.Services:
                targetValue = bindingContext.ActionContext.HttpContext.RequestServices.GetRequiredService(modelType);
                break;
        }

        return targetValue;
    }
}