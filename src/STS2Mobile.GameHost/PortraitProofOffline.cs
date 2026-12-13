using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

internal static partial class PortraitProof
{
    internal static void VerifyOfflineSimulator()
    {
        string? bundle = Path.GetDirectoryName(OS.GetExecutablePath());
        if (bundle == null || !File.Exists(Path.Combine(bundle, "Frameworks", "libsts2_simulator_metal.dylib")))
            throw new InvalidOperationException("Offline Play verification requires the simulator app.");

        const string probe = "api.steampowered.com";
        bool refusedProbe = false;
        if (!NetworkNameCheck.Install(host =>
            {
                if (host == probe) refusedProbe = true;
                return false;
            }))
            throw new InvalidOperationException("Could not install the offline Play verification rule.");

        try { Dns.GetHostAddresses(probe); }
        catch (SocketException) when (refusedProbe)
        {
            GD.Print("Offline Play proof: the installed deny-all rule refused the Steam lookup before Play.");
            return;
        }
        throw new InvalidOperationException("The offline Play verification rule did not block the Steam lookup.");
    }
}
