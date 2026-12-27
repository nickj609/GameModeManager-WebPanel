using System.Net;
using System.Net.Sockets;

namespace GmmPanel.Auth;

// Who a limit counts together: an address, and for IPv6 the /64 it's in. A home or a phone gets a whole /64, so counted
// one by one it could come from a new address each time and never meet a limit
public static class LimitKey
{
    public static string Of(IPAddress? address)
    {
        if (address == null)
            return "unknown";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        byte[] bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new IPAddress(bytes) + "/64";
    }
}
