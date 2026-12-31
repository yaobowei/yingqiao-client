using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace YingQiao.Session;

public sealed class Invitation
{
    public IPEndPoint Address { get; }
    internal byte[] Pin { get; }
    internal byte[] Secret { get; }

    internal Invitation(IPEndPoint address, byte[] pin, byte[] secret)
        => (Address, Pin, Secret) = (address, pin, secret);

    public static bool IsLan(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = ip.GetAddressBytes();
        return ip.Equals(IPAddress.Loopback) || b[0] == 10 ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
            (b[0] == 192 && b[1] == 168);
    }

    public static IEnumerable<IPAddress> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderBy(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).Where(IsLan).Append(IPAddress.Loopback).Distinct();

    // Never log invitations through an implicit ToString().
    public string Export() => $"YQ1|{Address}|{Convert.ToBase64String([..Pin, ..Secret])}";

    public static Invitation Parse(string value)
    {
        var bad = new FormatException("邀请格式有误，请完整复制以 YQ1 开头的邀请。");
        if (value.Length > 160) throw bad;
        var parts = value.Trim().Split('|');
        if (parts.Length != 3 || parts[0] != "YQ1" || parts[2].Length != 64 ||
            !IPEndPoint.TryParse(parts[1], out var ep) || ep.Port == 0 || !IsLan(ep.Address) ||
            ep.ToString() != parts[1]) throw bad;
        var bytes = new byte[48];
        if (!Convert.TryFromBase64String(parts[2],bytes,out int length) || length != bytes.Length)
            throw bad;
        return new Invitation(ep, bytes[..32], bytes[32..]);
    }

    internal bool VerifyPin(byte[]? hash) =>
        hash != null && CryptographicOperations.FixedTimeEquals(Pin, hash);
}
