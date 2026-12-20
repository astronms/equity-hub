using System.Runtime.InteropServices;
using System.Text;

namespace EquityHub.Infrastructure.MarketData;

public static class StooqKey
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string Service = "equity-hub.stooq";
    private const string Account = "apikey";
    private const int NotFound = -25300;

    public static string? Read()
    {
        if (OperatingSystem.IsMacOS())
        {
            var status = SecKeychainFindGenericPassword(0, Service.Length, Service, Account.Length, Account, out var length, out var data, out var item);
            if (status == 0)
            {
                try { return Marshal.PtrToStringUTF8(data, length); }
                finally { SecKeychainItemFreeContent(0, data); CFRelease(item); }
            }
            if (status != NotFound) throw new InvalidDataException("Nie udało się odczytać klucza z pęku kluczy macOS.");
        }
        return Environment.GetEnvironmentVariable("STOOQ_API_KEY");
    }

    public static void Save(string key)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsWhiteSpace) || key.Contains('='))
            throw new InvalidDataException("Wklej sam klucz, bez adresu URL i prefiksu apikey=.");
        var bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            var status = SecKeychainFindGenericPassword(0, Service.Length, Service, Account.Length, Account, out _, out var data, out var item);
            if (status == NotFound)
                status = SecKeychainAddGenericPassword(0, Service.Length, Service, Account.Length, Account, bytes.Length, bytes, 0);
            else if (status == 0)
            {
                SecKeychainItemFreeContent(0, data);
                try { status = SecKeychainItemModifyAttributesAndData(item, 0, bytes.Length, bytes); }
                finally { CFRelease(item); }
            }
            if (status != 0) throw new InvalidDataException("Nie udało się zapisać klucza w pęku kluczy macOS.");
        }
        finally { Array.Clear(bytes); }
    }

    [DllImport(Security)] private static extern int SecKeychainFindGenericPassword(nint chain, int serviceLength, string service, int accountLength, string account, out int length, out nint data, out nint item);
    [DllImport(Security)] private static extern int SecKeychainAddGenericPassword(nint chain, int serviceLength, string service, int accountLength, string account, int length, byte[] data, nint item);
    [DllImport(Security)] private static extern int SecKeychainItemModifyAttributesAndData(nint item, nint attributes, int length, byte[] data);
    [DllImport(Security)] private static extern int SecKeychainItemFreeContent(nint attributes, nint data);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint item);
}
