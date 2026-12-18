namespace XFlow.Crm.Core.Identity;

/// <summary>Password policy: at least 10 characters (max 128) with an upper-case letter, a lower-case letter and a digit.</summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 128;

    public static IReadOnlyList<string> Validate(string? password)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password))
        {
            errors.Add($"Mật khẩu phải có ít nhất {MinLength} ký tự / Password must be at least {MinLength} characters.");
            return errors;
        }
        if (password.Length < MinLength) errors.Add($"Mật khẩu phải có ít nhất {MinLength} ký tự / Password must be at least {MinLength} characters.");
        if (password.Length > MaxLength) errors.Add($"Mật khẩu tối đa {MaxLength} ký tự / Password must be at most {MaxLength} characters.");
        if (!password.Any(char.IsUpper)) errors.Add("Mật khẩu phải có chữ hoa / Password must contain an upper-case letter.");
        if (!password.Any(char.IsLower)) errors.Add("Mật khẩu phải có chữ thường / Password must contain a lower-case letter.");
        if (!password.Any(char.IsDigit)) errors.Add("Mật khẩu phải có chữ số / Password must contain a digit.");
        return errors;
    }

    public static bool IsValid(string? password) => Validate(password).Count == 0;
}
