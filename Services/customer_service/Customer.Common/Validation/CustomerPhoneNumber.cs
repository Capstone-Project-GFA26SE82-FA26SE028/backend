using System.Text.RegularExpressions;
using Customer.Common.Exceptions;

namespace Customer.Common.Validation;

public static class CustomerPhoneNumber
{
    public static string Normalize(string? phone)
    {
        if (!TryNormalize(phone, out var normalized))
        {
            throw new CustomerException(400, "Nhập số điện thoại 10 chữ số bắt đầu bằng 0, 9 chữ số thiếu số 0 đầu hoặc mã +84 hợp lệ.");
        }

        return normalized;
    }

    public static bool TryNormalize(string? phone, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(phone) || phone.Length > 40)
        {
            return false;
        }

        var value = Regex.Replace(phone.Trim(), @"[\s().-]", string.Empty);
        if (Regex.IsMatch(value, @"^\+?84[0-9]{9}$"))
        {
            value = "0" + value[(value.StartsWith('+') ? 3 : 2)..];
        }
        else if (Regex.IsMatch(value, @"^[1-9][0-9]{8}$"))
        {
            value = "0" + value;
        }

        if (!Regex.IsMatch(value, @"^0[1-9][0-9]{8}$"))
        {
            return false;
        }

        normalized = value;
        return true;
    }
}
