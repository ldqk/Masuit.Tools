using System.ComponentModel.DataAnnotations;
using System.Linq;

namespace Masuit.Tools.Core.Validator;

/// <summary>
/// 强密码验证，默认最小长度6，最大长度30，必须包含数字、字母、特殊符号
/// </summary>
public class ComplexPasswordAttribute : ValidationAttribute
{
    /// <summary>
    /// 必须包含数字
    /// </summary>
    public bool MustNumber { get; set; } = true;

    /// <summary>
    /// 必须包含小写或大写字母
    /// </summary>
    public bool MustLetter { get; set; } = true;

    /// <summary>
    /// 必须包含特殊符号
    /// </summary>
    public bool MustSymbol { get; set; } = true;

    private readonly int _minLength = 6;
    private readonly int _maxLength = 30;

    public ComplexPasswordAttribute()
    {
    }

    public ComplexPasswordAttribute(int minLength, int maxLength)
    {
        _minLength = minLength;
        _maxLength = maxLength;
    }

    /// <summary>
    /// 校验密码强度
    /// </summary>
    /// <param name="value"></param>
    /// <returns></returns>
    public override bool IsValid(object value)
    {
        string pwd = value?.ToString() ?? string.Empty;
        if (pwd.Length < _minLength || pwd.Length > _maxLength)
        {
            ErrorMessage = $"密码长度必须在{_minLength}到{_maxLength}个字符之间！";
            return false;
        }

        if ((!MustNumber || pwd.Any(c => c is >= '0' and <= '9')) &&
            (!MustLetter || pwd.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z')) &&
            (!MustSymbol || pwd.Any(c => c is >= '!' and <= '~' && c is not (>= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z'))))
        {
            return true;
        }

        string error = "密码强度值不够，密码";
        if (MustNumber && !pwd.Any(c => c is >= '0' and <= '9'))
        {
            error += "必须包含数字，";
        }

        if (MustLetter && !pwd.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))
        {
            error += "必须包含小写或大写字母，";
        }

        if (MustSymbol && !pwd.Any(c => c is >= '!' and <= '~' && c is not (>= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z')))
        {
            error += "必须包含至少一个特殊符号，";
        }

        ErrorMessage = error + $"长度必须在{_minLength}到{_maxLength}个字符之间！";
        return false;
    }
}
