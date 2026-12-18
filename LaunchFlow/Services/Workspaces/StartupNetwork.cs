using System.Net.NetworkInformation;

namespace LaunchFlow.Services;

public sealed record AdapterOption(string Id, string Name, bool Online);

public static class StartupNetwork
{
    public static bool Ready(string id, IReadOnlyList<AdapterOption> options) =>
        string.IsNullOrEmpty(id) || options.Any(a => a.Online && (id == "*" || a.Id == id));

    public static AdapterOption[] Read()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => new AdapterOption(n.Id, n.Name + " · " + n.Description,
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.GetIPProperties().UnicastAddresses.Any(u => !u.Address.IsIPv6LinkLocal &&
                        !System.Net.IPAddress.IsLoopback(u.Address) &&
                        !u.Address.ToString().StartsWith("169.254.",StringComparison.Ordinal))))
                .ToArray();
        }
        catch (NetworkInformationException) { return []; }
    }
}
