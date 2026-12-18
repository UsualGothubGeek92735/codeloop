using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScriptGPT;

/// <summary>
/// Native desktop window on Linux: a GTK window containing a VTE terminal that runs
/// the ScriptGPT terminal app. No browser and no web page involved.
/// </summary>
public static class NativeDesktopHost
{
    private const string Gtk = "libgtk-3.so.0";
    private const string Vte = "libvte-2.91.so.0";
    private const string GObject = "libgobject-2.0.so.0";

    private delegate void VoidCallback(IntPtr widget, IntPtr data);
    private delegate void SpawnCallback(IntPtr terminal, int pid, IntPtr error, IntPtr userData);

    private static readonly VoidCallback DestroyCallback = (_, _) => gtk_main_quit();
    private static readonly VoidCallback ChildExitedCallback = (_, _) => gtk_main_quit();
    private static readonly SpawnCallback SpawnedCallback = (_, pid, _, _) => _childPid = pid;
    private static int _childPid;

    public static bool TryRun(string workdir)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        try
        {
            if (gtk_init_check(IntPtr.Zero, IntPtr.Zero) == 0)
                return false;

            var window = gtk_window_new(0);
            gtk_window_set_title(window, "ScriptGPT");
            gtk_window_set_default_size(window, 1100, 720);
            gtk_window_set_icon_name(window, "scriptgpt");

            var terminal = vte_terminal_new();
            vte_terminal_set_scrollback_lines(terminal, 10000);
            vte_terminal_set_cursor_blink_mode(terminal, 2);
            var background = new GdkRgba { Red = 0.027, Green = 0.043, Blue = 0.071, Alpha = 1 };
            var foreground = new GdkRgba { Red = 0.902, Green = 0.929, Blue = 0.953, Alpha = 1 };
            vte_terminal_set_color_background(terminal, ref background);
            vte_terminal_set_color_foreground(terminal, ref foreground);

            gtk_container_add(window, terminal);
            g_signal_connect_data(
                window,
                "destroy",
                Marshal.GetFunctionPointerForDelegate(DestroyCallback),
                IntPtr.Zero,
                IntPtr.Zero,
                0);
            g_signal_connect_data(
                terminal,
                "child-exited",
                Marshal.GetFunctionPointerForDelegate(ChildExitedCallback),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            Spawn(terminal, workdir);
            gtk_widget_show_all(window);
            gtk_main();

            if (_childPid > 0)
            {
                try
                {
                    Process.GetProcessById(_childPid).Kill(entireProcessTree: true);
                }
                catch
                {
                    // Child already exited.
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static void Spawn(IntPtr terminal, string workdir)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var launcher = Path.Combine(home, ".local", "bin", "scriptgpt");
        if (!File.Exists(launcher))
            launcher = Environment.ProcessPath ?? "scriptgpt";

        var command = "exec \"" + launcher.Replace("\"", "\\\"") + "\" launch";
        var arguments = new[] { "/bin/sh", "-c", command };
        var pointers = arguments
            .Select(argument => Marshal.StringToCoTaskMemUTF8(argument))
            .Append(IntPtr.Zero)
            .ToArray();
        try
        {
            vte_terminal_spawn_async(
                terminal,
                0,
                workdir,
                pointers,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                -1,
                IntPtr.Zero,
                Marshal.GetFunctionPointerForDelegate(SpawnedCallback),
                IntPtr.Zero);
        }
        finally
        {
            foreach (var pointer in pointers)
                Marshal.FreeCoTaskMem(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdkRgba
    {
        public double Red;
        public double Green;
        public double Blue;
        public double Alpha;
    }

    [DllImport(Gtk)] private static extern int gtk_init_check(IntPtr argc, IntPtr argv);
    [DllImport(Gtk)] private static extern IntPtr gtk_window_new(int type);
    [DllImport(Gtk)] private static extern void gtk_window_set_title(IntPtr window, string title);
    [DllImport(Gtk)] private static extern void gtk_window_set_default_size(IntPtr window, int width, int height);
    [DllImport(Gtk)] private static extern void gtk_window_set_icon_name(IntPtr window, string name);
    [DllImport(Gtk)] private static extern void gtk_container_add(IntPtr container, IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_show_all(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_main();
    [DllImport(Gtk)] private static extern void gtk_main_quit();

    [DllImport(GObject, CharSet = CharSet.Ansi)]
    private static extern ulong g_signal_connect_data(
        IntPtr instance,
        string signal,
        IntPtr handler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [DllImport(Vte)] private static extern IntPtr vte_terminal_new();
    [DllImport(Vte)] private static extern void vte_terminal_set_scrollback_lines(IntPtr terminal, long lines);
    [DllImport(Vte)] private static extern void vte_terminal_set_cursor_blink_mode(IntPtr terminal, int mode);
    [DllImport(Vte)] private static extern void vte_terminal_set_color_background(IntPtr terminal, ref GdkRgba color);
    [DllImport(Vte)] private static extern void vte_terminal_set_color_foreground(IntPtr terminal, ref GdkRgba color);

    [DllImport(Vte)]
    private static extern void vte_terminal_spawn_async(
        IntPtr terminal,
        int ptyFlags,
        string? workingDirectory,
        IntPtr[] argv,
        IntPtr envv,
        int spawnFlags,
        IntPtr childSetup,
        IntPtr childSetupData,
        IntPtr childSetupDataDestroy,
        int timeout,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);
}
