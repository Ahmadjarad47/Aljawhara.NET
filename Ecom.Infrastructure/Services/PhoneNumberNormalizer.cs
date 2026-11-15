using System.Text.RegularExpressions;
using PhoneNumbers;

namespace Ecom.Infrastructure.Services;

public static class PhoneNumberNormalizer
{
    private const string DefaultRegion = "KW";
    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    public static string? Normalize(string? value, string defaultRegion = DefaultRegion)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 40) return null;

        var text = value.Trim();
        if (text.Any(c => !(char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '(' or ')'))) return null;

        text = text.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");
        if (text.StartsWith("00", StringComparison.Ordinal)) text = "+" + text[2..];
        if (!Regex.IsMatch(text, @"^\+?[0-9]+$")) return null;

        var region = defaultRegion.ToUpperInvariant();
        if (!Phones.GetSupportedRegions().Contains(region)) return null;

        try
        {
            var callingCode = Phones.GetCountryCodeForRegion(region).ToString();
            if (!text.StartsWith('+') && text.StartsWith(callingCode, StringComparison.Ordinal))
            {
                var explicitPhone = Phones.Parse("+" + text, null);
                if (Phones.IsValidNumber(explicitPhone) && explicitPhone.CountryCode.ToString() == callingCode)
                    return Phones.Format(explicitPhone, PhoneNumberFormat.E164);
            }

            var phone = Phones.Parse(text, region);
            if (!Phones.IsValidNumber(phone) || phone.HasExtension ||
                (!text.StartsWith('+') && !Phones.IsValidNumberForRegion(phone, region))) return null;

            return Phones.Format(phone, PhoneNumberFormat.E164);
        }
        catch (NumberParseException)
        {
            return null;
        }
    }
}
