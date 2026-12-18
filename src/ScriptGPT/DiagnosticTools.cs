namespace ScriptGPT;

public static class DiagnosticTools
{
    public static IEnumerable<Tool> Build() => new[]
    {
        new Tool(
            "ssh_status",
            "Show the SSH client, key, config, agent and server status on this machine.",
            new Dictionary<string, string>(),
            _ => SshSetup.StatusReport()),
        new Tool(
            "app_status",
            "Show the ScriptGPT installation, config, permission profile and background job status.",
            new Dictionary<string, string>(),
            _ =>
            {
                var installation = Installation.Current();
                var permissions = PermissionsStore.Load();
                return
                    $"install: {installation.InstallDir}{Environment.NewLine}" +
                    $"config:  {ConfigStore.ConfigPath}{Environment.NewLine}" +
                    $"permissions: {permissions.Profile} ({PermissionsStore.Path}){Environment.NewLine}" +
                    $"{permissions.Summary()}{Environment.NewLine}{Environment.NewLine}" +
                    $"background jobs:{Environment.NewLine}{BackgroundJobs.FormatList()}";
            }),
    };
}
