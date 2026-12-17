using System.Collections;
using System.Net.Mime;
using System.Reflection;
using System.Xml.Linq;
using Masuit.Tools.Extension.Object;
using Masuit.Tools.Systems;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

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
                            value = ConvertJsonValue(bindingContext, jtoken, modelType);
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
                                value = ConvertJsonValue(bindingContext, jtoken, modelType);
                            }
                            else
                            {
                                value = ConvertJsonValue(bindingContext, json, modelType);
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
                            if (!TryGetRequestValue(item, out var key, out var itemValue))
                            {
                                continue;
                            }

                            var propertyMetadata = bindingContext.ModelMetadata.Properties.FirstOrDefault(property =>
                                string.Equals(property.PropertyName, key, StringComparison.OrdinalIgnoreCase));
                            if (propertyMetadata == null || !IsPropertyBindingAllowed(bindingContext, modelType, key))
                            {
                                continue;
                            }

                            var property = modelType.GetProperty(key, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance);
                            property.SetValue(instance, ConvertRequestValue(bindingContext, itemValue, property.PropertyType));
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
        return IsPropertyBindingAllowed(bindingContext, bindingContext.ModelMetadata, modelType, key);
    }

    private static bool IsPropertyBindingAllowed(ModelBindingContext bindingContext, ModelMetadata modelMetadata, Type modelType, string key)
    {
        var propertyMetadata = modelMetadata.Properties.FirstOrDefault(property =>
            string.Equals(property.PropertyName, key, StringComparison.OrdinalIgnoreCase));
        if (propertyMetadata is not { IsBindingAllowed: true, IsReadOnly: false } ||
            bindingContext.PropertyFilter?.Invoke(propertyMetadata) == false)
        {
            return false;
        }

        return modelType.GetProperty(key, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance)?.GetSetMethod() != null;
    }

    private static object ConvertJsonValue(ModelBindingContext bindingContext, JToken token, Type modelType, ModelMetadata modelMetadata = null)
    {
        if (token.Type == JTokenType.String)
        {
            var text = token.Value<string>();
            if (TryParseJsonValue(text, modelType, out var json))
            {
                return FilterBindingAllowedProperties(bindingContext, modelType, json, modelMetadata).ToObject(modelType);
            }

            text.TryConvertTo(modelType, out var value);
            return value;
        }

        return FilterBindingAllowedProperties(bindingContext, modelType, token.DeepClone(), modelMetadata).ToObject(modelType);
    }

    private static object ConvertRequestValue(ModelBindingContext bindingContext, object value, Type modelType)
    {
        var text = value switch
        {
            string stringValue => stringValue,
            StringValues stringValues => stringValues.ToString(),
            _ => null
        };

        if (text != null && TryParseJsonValue(text, modelType, out var json))
        {
            return FilterBindingAllowedProperties(bindingContext, modelType, json).ToObject(modelType);
        }

        if (value is JToken token)
        {
            return FilterBindingAllowedProperties(bindingContext, modelType, token.DeepClone()).ToObject(modelType);
        }

        return value.ConvertObject(modelType);
    }

    private static bool TryParseJsonValue(string text, Type modelType, out JToken json)
    {
        json = null;
        if (string.IsNullOrWhiteSpace(text) || modelType.IsSimpleType())
        {
            return false;
        }

        try
        {
            json = JToken.Parse(text);
            while (json.Type == JTokenType.String)
            {
                var nestedText = json.Value<string>();
                if (string.IsNullOrWhiteSpace(nestedText) ||
                    nestedText.TrimStart()[0] is not ('{' or '[' or '"'))
                {
                    break;
                }

                json = JToken.Parse(nestedText);
            }

            return json is JObject or JArray;
        }
        catch (JsonReaderException)
        {
            json = null;
            return false;
        }
    }

    private static JToken FilterBindingAllowedProperties(ModelBindingContext bindingContext, Type modelType, JToken token, ModelMetadata modelMetadata = null)
    {
        if (token is JObject jsonObject)
        {
            if (IsDictionaryType(modelType))
            {
                var valueType = GetDictionaryValueType(modelType);
                if (valueType != null && valueType != typeof(object))
                {
                    foreach (var property in jsonObject.Properties().ToArray())
                    {
                        property.Value = FilterBindingAllowedProperties(bindingContext, valueType, property.Value);
                    }
                }

                return jsonObject;
            }

            if (typeof(JToken).IsAssignableFrom(modelType) || modelType == typeof(object))
            {
                return jsonObject;
            }

            if (modelMetadata?.ModelType != modelType)
            {
                modelMetadata = bindingContext.HttpContext.RequestServices.GetService<IModelMetadataProvider>()?.GetMetadataForType(modelType);
            }

            if (modelMetadata == null)
            {
                return new JObject();
            }

            if (modelMetadata.Properties.Count == 0)
            {
                return new JObject();
            }

            var jsonContract = JsonSerializer.CreateDefault().ContractResolver.ResolveContract(modelType) as JsonObjectContract;
            foreach (var property in jsonObject.Properties().ToArray())
            {
                var jsonProperty = jsonContract?.Properties.FirstOrDefault(candidate =>
                    string.Equals(candidate.PropertyName, property.Name, StringComparison.OrdinalIgnoreCase));
                var metadata = modelMetadata.Properties.FirstOrDefault(candidate =>
                    string.Equals(candidate.PropertyName, property.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.PropertyName, jsonProperty?.UnderlyingName, StringComparison.OrdinalIgnoreCase));

                if (metadata == null || !IsPropertyBindingAllowed(bindingContext, modelMetadata, modelType, metadata.PropertyName))
                {
                    property.Remove();
                    continue;
                }

                property.Value = FilterBindingAllowedProperties(bindingContext, metadata.ModelType, property.Value);
            }

            return jsonObject;
        }

        if (token is JArray jsonArray)
        {
            var elementType = GetCollectionElementType(modelType);
            if (elementType != null && elementType != typeof(object))
            {
                for (var index = 0; index < jsonArray.Count; index++)
                {
                    jsonArray[index] = FilterBindingAllowedProperties(bindingContext, elementType, jsonArray[index]);
                }
            }
        }

        return token;
    }

    private static bool IsDictionaryType(Type type)
    {
        return typeof(IDictionary).IsAssignableFrom(type) ||
               type.GetInterfaces().Append(type).Any(interfaceType =>
                   interfaceType.IsGenericType &&
                   (interfaceType.GetGenericTypeDefinition() == typeof(IDictionary<,>) ||
                    interfaceType.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));
    }

    private static Type GetDictionaryValueType(Type type)
    {
        return type.GetInterfaces().Append(type)
            .FirstOrDefault(interfaceType =>
                interfaceType.IsGenericType &&
                (interfaceType.GetGenericTypeDefinition() == typeof(IDictionary<,>) ||
                 interfaceType.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)))
            ?.GenericTypeArguments[1];
    }

    private static Type GetCollectionElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (IsDictionaryType(type) || type == typeof(string))
        {
            return null;
        }

        return type.GetInterfaces().Append(type)
            .FirstOrDefault(interfaceType =>
                interfaceType.IsGenericType && interfaceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GenericTypeArguments[0];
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