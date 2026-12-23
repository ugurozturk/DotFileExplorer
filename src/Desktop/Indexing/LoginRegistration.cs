using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace DotFileExplorer.Indexing;

internal static class LoginRegistration
{
    private const string Label = "com.github.ugurozturk.DotFileExplorer.indexer";

    public static async Task SetAsync(bool enabled, string executable)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            var file = Path.Combine(home, "Library", "LaunchAgents", Label + ".plist");
            await WriteAsync(file, enabled, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <plist version="1.0"><dict>
                  <key>Label</key><string>{Label}</string>
                  <key>ProgramArguments</key><array>
                    <string>{SecurityElement.Escape(executable)}</string><string>--indexer</string>
                  </array>
                  <key>RunAtLoad</key><true/>
                  <key>ProcessType</key><string>Background</string>
                </dict></plist>
                """);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User!.Value;
            var task = Label + "-" + sid;
            var tool = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            if (enabled)
            {
                var file = Path.GetTempFileName();
                try
                {
                    await File.WriteAllTextAsync(file, WindowsTask(sid, executable), System.Text.Encoding.Unicode);
                    if (!await RunAsync(tool, "/Create", "/TN", task, "/XML", file, "/F"))
                        throw new IOException("Oturum görevi oluşturulamadı.");
                }
                finally { File.Delete(file); }
            }
            else if (await RunAsync(tool, "/Query", "/TN", task) &&
                !await RunAsync(tool, "/Delete", "/TN", task, "/F"))
                throw new IOException("Oturum görevi kaldırılamadı.");
            return;
        }
        var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        var unit = Path.Combine(config, "systemd", "user", Label + ".service");
        var desktop = Path.Combine(config, "autostart", Label + ".desktop");
        var quoted = executable.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("%", "%%", StringComparison.Ordinal);
        const string systemctl = "/usr/bin/systemctl";
        if (File.Exists(systemctl) && (enabled || File.Exists(unit)))
        {
            if (enabled)
            {
                await WriteAsync(unit, true, $"""
                    [Unit]
                    Description=DotFileExplorer Indexer
                    [Service]
                    ExecStart="{quoted.Replace("$", "$$", StringComparison.Ordinal)}" --indexer
                    [Install]
                    WantedBy=default.target
                    """);
                if (await RunAsync(systemctl, "--user", "enable", Label + ".service"))
                {
                    if (File.Exists(desktop)) File.Delete(desktop);
                    return;
                }
            }
            else await RunAsync(systemctl, "--user", "disable", Label + ".service");
            File.Delete(unit);
        }
        await WriteAsync(desktop, enabled, $"""
            [Desktop Entry]
            Type=Application
            Name=DotFileExplorer Indexer
            Exec="{quoted.Replace("$", "\\\\$", StringComparison.Ordinal).Replace("`", "\\\\`", StringComparison.Ordinal)}" --indexer
            Terminal=false
            """);
    }

    internal static string WindowsTask(string sid, string executable) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><UserId>{sid}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="User">
            <UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel>
          </Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="User"><Exec>
            <Command>{SecurityElement.Escape(executable)}</Command><Arguments>--indexer</Arguments>
          </Exec></Actions>
        </Task>
        """;

    private static async Task WriteAsync(string file, bool enabled, string content)
    {
        if (!enabled)
        {
            if (File.Exists(file)) File.Delete(file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, content);
    }

    private static async Task<bool> RunAsync(string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { return false; }
        return process.ExitCode == 0;
    }
}
