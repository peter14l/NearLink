using System.Diagnostics;

namespace NearLink.Avalonia.Services;

public static class NativeNotifier
{
    public static bool TryNotify(string appName, string title, string body)
    {
        try
        {
            string summary = string.IsNullOrWhiteSpace(title)
                ? (string.IsNullOrWhiteSpace(appName) ? "NearLink" : appName)
                : (string.IsNullOrWhiteSpace(appName) ? title : $"{appName} — {title}");

            var psi = new ProcessStartInfo
            {
                FileName = "notify-send",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--app-name=NearLink");
            psi.ArgumentList.Add("--icon=nearlink");
            psi.ArgumentList.Add(summary);
            if (!string.IsNullOrWhiteSpace(body))
            {
                psi.ArgumentList.Add(body);
            }

            using var proc = Process.Start(psi);
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }
}
