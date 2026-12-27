using System.Net;

namespace GmmPanel.Auth;

// One entry of Panel:TrustedProxies: an address (10.0.0.5) or a range (10.0.0.0/8). Anything else stops the start with words
// that name the setting: a panel that ignored it would answer every visit with 400
public static class TrustedProxy
{
    public static System.Net.IPNetwork Parse(string text)
    {
        text = text.Trim();
        if (IPAddress.TryParse(text, out IPAddress? one))
            return new System.Net.IPNetwork(one, one.GetAddressBytes().Length * 8);
        if (System.Net.IPNetwork.TryParse(text, out System.Net.IPNetwork range))
            return range;
        throw new InvalidOperationException($"Panel:TrustedProxies has \"{text}\", which isn't an address (10.0.0.5) or a range (10.0.0.0/8).");
    }
}
