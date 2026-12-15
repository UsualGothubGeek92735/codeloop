using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeLoop;

/// <summary>
/// Native desktop chat UI on Linux using GTK3 directly (no web page, no browser,
/// no terminal). A GTK window with a sidebar, styled transcript, composer and
/// dialogs drives the same agent as the CLI.
/// </summary>
public static class GtkDesktopHost
{
    private const string Gtk = "libgtk-3.so.0";
    private const string Gdk = "libgdk-3.so.0";
    private const string GObject = "libgobject-2.0.so.0";
    private const string Glib = "libglib-2.0.so.0";

    private delegate void WidgetCallback(IntPtr widget, IntPtr data);
    private delegate int IdleCallback(IntPtr data);

    private static readonly WidgetCallback OnDestroy = (_, _) => gtk_main_quit();
    private static readonly WidgetCallback OnSend = (_, _) => SendMessage();
    private static readonly WidgetCallback OnNewChat = (_, _) => NewChat();
    private static readonly WidgetCallback OnPermissions = (_, _) => ShowInfo("Permissions", PermissionsStore.Load().Summary() + Environment.NewLine + Environment.NewLine + PermissionsStore.Path);
    private static readonly WidgetCallback OnAudit = (_, _) => ShowAudit();
    private static readonly WidgetCallback OnSsh = (_, _) => ShowInfo("SSH status", SshSetup.StatusReport());
    private static readonly WidgetCallback OnManage = (_, _) => ShowManage();
    private static readonly (string Label, string Prompt)[] SuggestionItems =
    {
        ("Debug", "/debug"),
        ("SSH debug", "/ssh-debug"),
        ("Run tests", "/test"),
        ("Explain folder", "/explain the files in this folder"),
    };

    private static readonly WidgetCallback OnQuit = (_, _) => gtk_widget_destroy(_window);
    private static readonly WidgetCallback OnCopy = (_, _) => CopyLastAnswer();
    private static readonly WidgetCallback OnVoice = (_, _) => ToggleVoice();
    private static readonly WidgetCallback OnSuggestion = (_, data) =>
    {
        var index = data.ToInt32();
        if (index < 0 || index >= SuggestionItems.Length)
            return;
        gtk_entry_set_text(_entry, SuggestionItems[index].Prompt);
        gtk_widget_grab_focus(_entry);
        SendMessage();
    };
    private static readonly IdleCallback OnIdle = InvokeIdle;

    private static IntPtr _window;
    private static IntPtr _chatBox;
    private static IntPtr _chatScrolled;
    private static IntPtr _entry;
    private static IntPtr _sendButton;
    private static IntPtr _spinner;
    private static IntPtr _statusLabel;
    private static IntPtr _modelLabel;
    private static IntPtr _suggestions;
    private static string _lastAssistantText = "";
    private static CancellationTokenSource? _voiceCancellation;
    private static readonly List<IntPtr> ChatWidgets = new();
    private static Config _config = new();
    private static string _workdir = ".";
    private static bool _assumeYes;
    private static bool _busy;

    public static bool TryRun(Config config, string workdir, bool assumeYes)
    {
        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            if (gtk_init_check(IntPtr.Zero, IntPtr.Zero) == 0)
                return false;

            _config = config;
            _workdir = Path.GetFullPath(workdir);
            _assumeYes = assumeYes;
            BuildWindow();
            gtk_widget_show_all(_window);
            gtk_widget_hide(_spinner);
            Preflight();
            gtk_main();
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static void BuildWindow()
    {
        var permissions = PermissionsStore.Load();
        _window = gtk_window_new(0);
        gtk_window_set_title(_window, "CodeLoop");
        gtk_window_set_default_size(_window, 1180, 760);
        gtk_window_set_icon_name(_window, "codeloop");
        gtk_window_set_position(_window, 1);
        g_signal_connect_data(_window, "destroy", Fp(OnDestroy), IntPtr.Zero, IntPtr.Zero, 0);
        ApplyCss();

        var root = gtk_box_new(1, 0);
        gtk_container_add(_window, root);

        // Sidebar
        var sidebar = gtk_box_new(0, 10);
        gtk_widget_set_size_request(sidebar, 252, -1);
        AddClass(sidebar, "sidebar");
        gtk_box_pack_start(root, sidebar, false, false, 0);

        var brand = Label("<span size=\"x-large\" weight=\"bold\">◆ CodeLoop</span>", "brand", selectable: false);
        gtk_box_pack_start(sidebar, brand, false, false, 0);
        gtk_box_pack_start(sidebar, Label("local AI agent", "sub", selectable: false), false, false, 0);
        gtk_box_pack_start(sidebar, gtk_separator_new(0), false, false, 4);

        gtk_box_pack_start(sidebar, Label("MODEL", "section", selectable: false), false, false, 4);
        _modelLabel = Label(Escape(_config.Model), "value", selectable: false);
        gtk_box_pack_start(sidebar, _modelLabel, false, false, 0);
        gtk_box_pack_start(sidebar, Label("PROFILE", "section", selectable: false), false, false, 4);
        gtk_box_pack_start(sidebar, Label(Escape(permissions.Profile), "value", selectable: false), false, false, 0);
        gtk_box_pack_start(sidebar, Label("WORKDIR", "section", selectable: false), false, false, 4);
        gtk_box_pack_start(sidebar, Label(Escape(ShortPath(_workdir)), "value", selectable: false), false, false, 0);
        gtk_box_pack_start(sidebar, gtk_separator_new(0), false, false, 6);

        gtk_box_pack_start(sidebar, Button("New chat", OnNewChat), false, false, 0);
        gtk_box_pack_start(sidebar, Button("Voice chat", OnVoice), false, false, 0);
        gtk_box_pack_start(sidebar, Button("Permissions", OnPermissions), false, false, 0);
        gtk_box_pack_start(sidebar, Button("Audit log", OnAudit), false, false, 0);
        gtk_box_pack_start(sidebar, Button("SSH status", OnSsh), false, false, 0);
        gtk_box_pack_start(sidebar, Button("Manage app", OnManage), false, false, 0);
        gtk_box_pack_end(sidebar, Button("Quit", OnQuit), false, false, 0);

        // Main
        var main = gtk_box_new(0, 0);
        gtk_box_pack_start(root, main, true, true, 0);

        var header = gtk_box_new(1, 8);
        AddClass(header, "header");
        gtk_box_pack_start(main, header, false, false, 0);
        gtk_box_pack_start(header, Label("<b>CodeLoop</b>", null, selectable: false), false, false, 0);
        _spinner = gtk_spinner_new();
        gtk_widget_hide(_spinner);
        _statusLabel = Label("Ready", "status", selectable: false);
        var headerRight = gtk_box_new(1, 8);
        gtk_box_pack_end(header, headerRight, false, false, 0);
        gtk_box_pack_start(headerRight, _spinner, false, false, 0);
        gtk_box_pack_start(headerRight, _statusLabel, false, false, 0);
        gtk_box_pack_start(headerRight, Button("New", OnNewChat), false, false, 0);
        gtk_box_pack_start(headerRight, Button("Copy", OnCopy), false, false, 0);

        _chatScrolled = gtk_scrolled_window_new(IntPtr.Zero, IntPtr.Zero);
        gtk_scrolled_window_set_policy(_chatScrolled, 1, 1);
        AddClass(_chatScrolled, "chat");
        _chatBox = gtk_box_new(0, 7);
        gtk_widget_set_margin_start(_chatBox, 18);
        gtk_widget_set_margin_end(_chatBox, 18);
        gtk_widget_set_margin_top(_chatBox, 14);
        gtk_widget_set_margin_bottom(_chatBox, 14);
        gtk_container_add(_chatScrolled, _chatBox);
        gtk_box_pack_start(main, _chatScrolled, true, true, 0);

        _suggestions = gtk_box_new(1, 6);
        AddClass(_suggestions, "suggestions");
        gtk_box_pack_start(main, _suggestions, false, false, 0);
        for (var index = 0; index < SuggestionItems.Length; index++)
        {
            var chip = gtk_button_new_with_label(SuggestionItems[index].Label);
            g_signal_connect_data(chip, "clicked", Fp(OnSuggestion), new IntPtr(index), IntPtr.Zero, 0);
            gtk_box_pack_start(_suggestions, chip, false, false, 0);
        }

        var composer = gtk_box_new(0, 8);
        AddClass(composer, "composer");
        _entry = gtk_entry_new();
        gtk_entry_set_placeholder_text(_entry, "Ask CodeLoop to build, fix, run or research something…");
        g_signal_connect_data(_entry, "activate", Fp(OnSend), IntPtr.Zero, IntPtr.Zero, 0);
        gtk_box_pack_start(composer, _entry, true, true, 0);
        _sendButton = Button("Send", OnSend);
        AddClass(_sendButton, "send");
        gtk_box_pack_start(composer, _sendButton, false, false, 0);
        gtk_box_pack_start(main, composer, false, false, 0);
        var hint = Label("Enter to send · /debug and /ssh-debug are AI task commands · risky actions ask first", "hint", selectable: false);
        gtk_widget_set_halign(hint, 3);
        gtk_box_pack_start(main, hint, false, false, 0);

        AddChat("assistant", MarkdownToPango(
            "Hi, I'm CodeLoop. I can write code, run commands, use SSH, search the web and more.\n\nWhat should we build?"),
            role: "◆ CodeLoop");
    }

    private static void Preflight()
    {
        _ = Task.Run(() =>
        {
            try
            {
                SshSetup.EnsureBasics(new Ui());
                var ssh = SshSetup.StatusReport().Replace(Environment.NewLine, "  ·  ");
                Post(() => AddChat("thought", Escape("SSH: " + ssh)));
            }
            catch (Exception ex)
            {
                Post(() => AddChat("error", "SSH setup failed: " + Escape(ex.Message)));
            }

            try
            {
                if (!Bootstrap.ServerUp(_config.OllamaUrl))
                {
                    Post(() => AddChat(
                        "error",
                        $"Ollama is offline at {Escape(_config.OllamaUrl)}. Run `codeloop setup` or start it."));
                    return;
                }
                var models = new OllamaClient(_config.Model, _config.OllamaUrl).ListModels();
                if (models.Count == 0)
                {
                    Post(() => AddChat("error", "No Ollama model is installed. Run `codeloop setup`."));
                    return;
                }

                var model = _config.Model;
                if (!models.Contains(model))
                {
                    var recommended = HardwareDetector.RecommendModel(HardwareDetector.Detect()).Name;
                    model = models.Contains(recommended)
                        ? recommended
                        : models.FirstOrDefault(name => name.Contains("coder", StringComparison.OrdinalIgnoreCase))
                          ?? models[0];
                    var chosen = model;
                    Post(() =>
                    {
                        _config.Model = chosen;
                        gtk_label_set_markup(_modelLabel, Escape(chosen));
                        AddChat("review", $"Configured model was missing; using {Escape(chosen)}.");
                    });
                }
                Post(() => AddChat("assistant", $"Model ready: {Escape(model)}"));
            }
            catch (Exception ex)
            {
                Post(() => AddChat("error", "Model check failed: " + Escape(ex.Message)));
            }
        });
    }

    private static void SendMessage()
    {
        if (_busy)
            return;
        var text = Marshal.PtrToStringUTF8(gtk_entry_get_text(_entry))?.Trim();
        if (string.IsNullOrEmpty(text))
            return;
        gtk_entry_set_text(_entry, "");
        gtk_widget_hide(_suggestions);
        AddChat("user", Escape(text), alignEnd: true, role: "You");
        SetBusy(true);

        var session = new DesktopSession(_config, _workdir, _assumeYes);
        var ui = new GtkAgentUi();
        _ = Task.Run(() =>
        {
            try
            {
                var agent = session.CreateAgent(ui);
                var answer = agent.Run(text);
                Post(() =>
                {
                    _lastAssistantText = answer;
                    AddChat("assistant", MarkdownToPango(answer), role: "◆ CodeLoop");
                    SetBusy(false);
                });
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    AddChat("error", Escape($"Error: {ex.Message}"));
                    SetBusy(false);
                });
            }
        });
    }

    private static void SetBusy(bool busy)
    {
        _busy = busy;
        gtk_widget_set_sensitive(_entry, busy ? 0 : 1);
        gtk_widget_set_sensitive(_sendButton, busy ? 0 : 1);
        if (busy)
        {
            gtk_widget_show(_spinner);
            gtk_spinner_start(_spinner);
        }
        else
        {
            gtk_spinner_stop(_spinner);
            gtk_widget_hide(_spinner);
            gtk_label_set_markup(_statusLabel, "Ready");
        }
        if (!busy)
            gtk_widget_grab_focus(_entry);
    }

    private static void SetStatus(string text) => gtk_label_set_markup(_statusLabel, Escape(text));

    private static void NewChat()
    {
        if (_busy)
            return;
        foreach (var widget in ChatWidgets)
            gtk_widget_destroy(widget);
        ChatWidgets.Clear();
        _lastAssistantText = "";
        gtk_widget_show(_suggestions);
        AddChat("assistant", MarkdownToPango("New chat. What should we build?"), role: "◆ CodeLoop");
    }

    private static void ToggleVoice()
    {
        if (_voiceCancellation is not null)
        {
            _voiceCancellation.Cancel();
            _voiceCancellation.Dispose();
            _voiceCancellation = null;
            AddChat("tool", "<b>voice</b> stopped");
            return;
        }

        if (!_config.VoiceEnabled)
        {
            ShowInfo(
                "Voice chat",
                "Voice chat is turned off. Enable it in the CodeLoop Companion app (Voice → Voice chat).");
            return;
        }

        var backends = Voice.Detect(_config);
        if (!backends.ReadyForChat)
        {
            ShowInfo("Voice chat", backends.Details);
            return;
        }

        _voiceCancellation = new CancellationTokenSource();
        var token = _voiceCancellation.Token;
        AddChat(
            "tool",
            $"<b>voice</b> listening for \"{Escape(_config.WakeWord)}\" - click Voice chat again to stop");
        _ = Task.Run(() =>
        {
            try
            {
                Voice.RunSession(
                    _config,
                    message => Post(() => AddChat("thought", Escape(message))),
                    prompt =>
                    {
                        var session = new DesktopSession(_config, _workdir, _assumeYes);
                        var agentUi = new GtkAgentUi();
                        var agent = session.CreateAgent(agentUi);
                        var answer = agent.Run(prompt);
                        Post(() =>
                        {
                            _lastAssistantText = answer;
                            AddChat("assistant", MarkdownToPango(answer), role: "◆ CodeLoop");
                        });
                        return answer;
                    },
                    token);
            }
            finally
            {
                Post(() =>
                {
                    _voiceCancellation?.Dispose();
                    _voiceCancellation = null;
                });
            }
        });
    }

    private static void CopyLastAnswer()
    {        if (string.IsNullOrEmpty(_lastAssistantText))
            return;
        try
        {
            var atom = gdk_atom_intern("CLIPBOARD", 0);
            var clipboard = gtk_clipboard_get(atom);
            gtk_clipboard_set_text(clipboard, _lastAssistantText, -1);
            SetStatus("Copied");
        }
        catch
        {
            // Clipboard can be unavailable in headless sessions.
        }
    }

    private static void ShowAudit()
    {
        var entries = new AuditLog().Tail(30);
        var text = entries.Count == 0
            ? "No audit entries yet."
            : string.Join(
                Environment.NewLine,
                entries.Select(entry =>
                    $"{entry.Timestamp}  {entry.Decision,-12} {entry.Tool}{Environment.NewLine}    {Trim(entry.Result, 160)}"));
        ShowInfo("Audit log", text);
    }

    private static void ShowManage()
    {
        var dialog = gtk_dialog_new();
        gtk_window_set_title(dialog, "Manage CodeLoop");
        gtk_window_set_transient_for(dialog, _window);
        gtk_window_set_modal(dialog, 1);
        gtk_dialog_add_button(dialog, "Update", 1);
        gtk_dialog_add_button(dialog, "Repair", 2);
        gtk_dialog_add_button(dialog, "Delete", 3);
        gtk_dialog_add_button(dialog, "Cancel", 0);
        var content = gtk_dialog_get_content_area(dialog);
        gtk_box_pack_start(content, Label("Choose an action for this installation:", null), false, false, 12);
        gtk_box_pack_start(content, Label(Escape(Installation.Current().InstallDir), "value"), false, false, 0);
        gtk_widget_show_all(dialog);
        var response = gtk_dialog_run(dialog);
        gtk_widget_destroy(dialog);

        if (response is not (1 or 2 or 3))
            return;
        if (response == 3 && !ShowConfirm("Delete CodeLoop?\n\nLaunchers and the desktop shortcut are removed. Settings are kept."))
            return;

        var action = response == 1 ? "update" : response == 2 ? "repair" : "delete";
        AddChat("tool", $"<b>{action}</b> installation…");
        SetBusy(true);
        _ = Task.Run(() =>
        {
            var installation = Installation.Current();
            var message = action switch
            {
                "update" => installation.Update(),
                "repair" => installation.Repair(),
                _ => installation.Delete(),
            };
            Post(() =>
            {
                AddChat("observation", Escape(message));
                SetBusy(false);
                if (action == "delete")
                    gtk_main_quit();
            });
        });
    }

    private static void ShowInfo(string title, string text)
    {
        var dialog = gtk_dialog_new();
        gtk_window_set_title(dialog, title);
        gtk_window_set_transient_for(dialog, _window);
        gtk_window_set_modal(dialog, 1);
        gtk_dialog_add_button(dialog, "Close", 0);
        var content = gtk_dialog_get_content_area(dialog);
        var label = Label(Escape(text), "dialog-text");
        gtk_label_set_selectable(label, 1);
        var scrolled = gtk_scrolled_window_new(IntPtr.Zero, IntPtr.Zero);
        gtk_widget_set_size_request(scrolled, 620, 360);
        gtk_container_add(scrolled, label);
        gtk_box_pack_start(content, scrolled, true, true, 12);
        gtk_widget_show_all(dialog);
        gtk_dialog_run(dialog);
        gtk_widget_destroy(dialog);
    }

    private static bool ShowConfirm(string question)
    {
        var dialog = gtk_dialog_new();
        gtk_window_set_title(dialog, "CodeLoop");
        gtk_window_set_transient_for(dialog, _window);
        gtk_window_set_modal(dialog, 1);
        gtk_dialog_add_button(dialog, "Deny", 0);
        gtk_dialog_add_button(dialog, "Approve", 1);
        var content = gtk_dialog_get_content_area(dialog);
        var label = Label(Escape(question), "dialog-text");
        gtk_box_pack_start(content, label, false, false, 16);
        gtk_widget_show_all(dialog);
        var response = gtk_dialog_run(dialog);
        gtk_widget_destroy(dialog);
        return response == 1;
    }

    // ---------------------------------------------------------------- chat rendering

    private static void AddChat(string cssClass, string markup, bool alignEnd = false, string? role = null)
    {
        if (role is not null)
        {
            var header = Label(role, "role", selectable: false);
            if (alignEnd)
                gtk_widget_set_halign(header, 2);
            gtk_box_pack_start(_chatBox, header, false, false, 0);
            gtk_widget_show(header);
            ChatWidgets.Add(header);
        }

        var label = gtk_label_new(null);
        gtk_label_set_markup(label, markup);
        gtk_label_set_line_wrap(label, 1);
        gtk_label_set_line_wrap_mode(label, 2);
        gtk_label_set_xalign(label, 0);
        gtk_label_set_selectable(label, 1);
        gtk_label_set_max_width_chars(label, 100);
        gtk_widget_set_halign(label, alignEnd ? 2 : 1);
        AddClass(label, cssClass);
        gtk_box_pack_start(_chatBox, label, false, false, 0);
        gtk_widget_show(label);
        ChatWidgets.Add(label);
        ScrollToBottom();
    }

    private static void AddObservation(string text)
    {
        var isError = text.StartsWith("ERROR", StringComparison.Ordinal) ||
                      text.StartsWith("DENIED", StringComparison.Ordinal) ||
                      text.StartsWith("BLOCKED", StringComparison.Ordinal);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var preview = string.Join('\n', lines.Take(12).Select(line => Trim(line, 150)));
        if (lines.Length > 12)
            preview += $"\n… {lines.Length - 12} more line(s)";

        var expander = gtk_expander_new(isError ? "error details" : $"output · {lines.Length} line(s)");
        gtk_expander_set_expanded(expander, isError ? 1 : 0);
        var label = Label(Escape(preview), "observation-text");
        gtk_container_add(expander, label);
        AddClass(expander, "expander");
        gtk_box_pack_start(_chatBox, expander, false, false, 0);
        gtk_widget_show_all(expander);
        ChatWidgets.Add(expander);
        ScrollToBottom();
    }

    private static void ScrollToBottom()
    {
        var adjustment = gtk_scrolled_window_get_vadjustment(_chatScrolled);
        var upper = gtk_adjustment_get_upper(adjustment);
        var page = gtk_adjustment_get_page_size(adjustment);
        gtk_adjustment_set_value(adjustment, Math.Max(0, upper - page));
    }

    private static string MarkdownToPango(string text)
    {
        var builder = new StringBuilder();
        var inCode = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                builder.Append(inCode
                    ? "<span font_family=\"monospace\" foreground=\"#9fb0c8\">"
                    : "</span>");
                builder.Append('\n');
                continue;
            }
            if (inCode)
            {
                builder.Append(Escape(raw)).Append('\n');
                continue;
            }

            var line = Escape(raw);
            line = Regex.Replace(line, @"\*\*([^*]+)\*\*", "<b>$1</b>");
            line = Regex.Replace(
                line,
                @"`([^`]+)`",
                "<span font_family=\"monospace\" foreground=\"#a5b4fc\">$1</span>");
            if (line.StartsWith("### ", StringComparison.Ordinal))
                line = "<b>" + line[4..] + "</b>";
            else if (line.StartsWith("## ", StringComparison.Ordinal))
                line = "<b><span size=\"large\">" + line[3..] + "</span></b>";
            else if (line.StartsWith("# ", StringComparison.Ordinal))
                line = "<b><span size=\"x-large\">" + line[2..] + "</span></b>";
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                line = "  • " + line[2..];
            builder.Append(line).Append('\n');
        }
        if (inCode)
            builder.Append("</span>");
        return builder.ToString().TrimEnd();
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";

    // ---------------------------------------------------------------- agent UI bridge

    private sealed class GtkAgentUi : IAgentUi
    {
        public T Status<T>(string text, Func<T> action)
        {
            Post(() => SetStatus(text));
            try
            {
                return action();
            }
            finally
            {
                Post(() => SetStatus("Working…"));
            }
        }

        public void Thought(string text)
        {
            var first = text.Replace("\r\n", "\n").Split('\n')[0].Trim();
            if (first.Length == 0)
                return;
            Post(() => AddChat("thought", "<i>∴ " + Escape(Trim(first, 220)) + "</i>"));
        }

        public void Warn(string text) => Post(() => AddChat("review", "⚠ " + Escape(text)));

        public void ToolCall(string name, System.Text.Json.JsonElement args)
        {
            var rendered = args.GetRawText().Replace("\n", " ");
            Post(() => AddChat(
                "tool",
                $"◆ <b>{Escape(name)}</b>  <span foreground=\"#8b9bb4\">{Escape(Trim(rendered, 160))}</span>"));
        }

        public void Observation(string text) => Post(() => AddObservation(text));

        public bool Confirm(string question)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() => completion.TrySetResult(ShowConfirm(question)));
            return completion.Task.Wait(TimeSpan.FromMinutes(5)) && completion.Task.Result;
        }

        public void ReviewIssues(int round, IReadOnlyList<string> issues)
        {
            var body = string.Join('\n', issues.Select(issue => "  • " + issue));
            Post(() => AddChat("review", $"◇ self-review {round}: {issues.Count} issue(s)\n{Escape(body)}"));
        }

        public void ReviewClean(int round) =>
            Post(() => AddChat("review", $"◇ self-review {round}: clean"));

        public void ReviewCapped(int rounds) =>
            Post(() => AddChat("review", $"⚠ self-review reached {rounds} rounds; final cleanup."));
    }

    private static void Post(Action action)
    {
        var handle = GCHandle.Alloc(action);
        g_idle_add(Fp(OnIdle), GCHandle.ToIntPtr(handle));
    }

    private static int InvokeIdle(IntPtr data)
    {
        var handle = GCHandle.FromIntPtr(data);
        try
        {
            if (handle.Target is Action action)
                action();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
        finally
        {
            handle.Free();
        }
        return 0;
    }

    private static IntPtr Fp(Delegate callback) => Marshal.GetFunctionPointerForDelegate(callback);

    // ---------------------------------------------------------------- helpers

    private static IntPtr Label(string markup, string? cssClass, bool selectable = true)
    {
        var label = gtk_label_new(null);
        gtk_label_set_markup(label, markup);
        gtk_label_set_xalign(label, 0);
        gtk_label_set_line_wrap(label, 1);
        gtk_label_set_line_wrap_mode(label, 2);
        if (selectable)
            gtk_label_set_selectable(label, 1);
        if (cssClass is not null)
            AddClass(label, cssClass);
        return label;
    }

    private static IntPtr Button(string text, WidgetCallback callback)
    {
        var button = gtk_button_new_with_label(text);
        g_signal_connect_data(button, "clicked", Fp(callback), IntPtr.Zero, IntPtr.Zero, 0);
        return button;
    }

    private static void AddClass(IntPtr widget, string name) =>
        gtk_style_context_add_class(gtk_widget_get_style_context(widget), name);

    private static void ApplyCss()
    {
        var css = """
window { background-color: #070b12; color: #e8eef8; }
label { color: #e8eef8; }
.sidebar { background-color: #0a101b; padding: 18px; border-right: 1px solid rgba(148,163,184,0.14); }
.brand { color: #e8eef8; margin-bottom: 2px; }
.sub { color: #8b9bb4; font-size: 11px; }
.section { color: #5b6b84; font-size: 9px; font-weight: 700; margin-top: 6px; }
.value { color: #22d3ee; font-family: monospace; font-size: 11px; }
.header { padding: 12px 22px; border-bottom: 1px solid rgba(148,163,184,0.14); }
.status { color: #8b9bb4; font-size: 11px; }
.chat { background-color: #070b12; }
.user {
  background-color: rgba(34,211,238,0.10);
  border: 1px solid rgba(34,211,238,0.22);
  border-radius: 12px; padding: 8px 12px; color: #dff8ff; margin: 4px 0;
}
.assistant {
  background-color: #0d1420;
  border: 1px solid rgba(148,163,184,0.14);
  border-radius: 12px; padding: 10px 14px; margin: 4px 0;
}
.tool { color: #22d3ee; font-family: monospace; font-size: 12px; margin-left: 4px; }
.thought { color: #7d8aa0; font-size: 12px; margin-left: 4px; }
.observation { color: #8b9bb4; font-family: monospace; font-size: 11px; margin-left: 20px; }
.review { color: #fbbf24; font-size: 12px; margin-left: 4px; }
.error { color: #f87171; font-size: 12px; margin-left: 4px; }
.composer { padding: 10px 18px 16px; }
.hint { color: #5b6b84; font-size: 10px; padding-bottom: 12px; }
.role { color: #5b6b84; font-size: 9px; font-weight: 700; margin-top: 6px; }
.suggestions { padding: 0 18px 8px; }
.suggestions button { font-size: 11px; padding: 3px 12px; border-radius: 999px; }
.header button { font-size: 11px; padding: 3px 9px; }
.expander { margin-left: 22px; }
.observation-text { color: #8b9bb4; font-family: monospace; font-size: 11px; }
.send {
  background-image: linear-gradient(135deg, #22d3ee, #a78bfa);
  color: #041018; font-weight: 700; border: none; border-radius: 8px;
  padding: 4px 16px; box-shadow: none;
}
.send:hover { background-image: linear-gradient(135deg, #67e8f9, #c4b5fd); }
.send:disabled { opacity: 0.4; }
entry {
  background-color: #111a2b; color: #e8eef8;
  border: 1px solid rgba(148,163,184,0.22);
  border-radius: 9px; padding: 7px 10px;
}
entry:focus { border-color: rgba(34,211,238,0.45); }
button {
  background-image: none;
  background-color: rgba(148,163,184,0.08);
  color: #e8eef8;
  border: 1px solid rgba(148,163,184,0.16);
  border-radius: 8px; padding: 6px 10px; box-shadow: none;
}
button:hover { background-color: rgba(34,211,238,0.12); border-color: rgba(34,211,238,0.35); }
.dialog-text { font-family: monospace; font-size: 11px; }
""";
        var provider = gtk_css_provider_new();
        gtk_css_provider_load_from_data(provider, css, -1, IntPtr.Zero);
        gtk_style_context_add_provider_for_screen(gdk_screen_get_default(), provider, 800);
    }

    // ---------------------------------------------------------------- P/Invoke

    [DllImport(Gtk)] private static extern int gtk_init_check(IntPtr argc, IntPtr argv);
    [DllImport(Gtk)] private static extern void gtk_main();
    [DllImport(Gtk)] private static extern void gtk_main_quit();

    [DllImport(Gtk)] private static extern IntPtr gtk_window_new(int type);
    [DllImport(Gtk)] private static extern void gtk_window_set_title(IntPtr window, string title);
    [DllImport(Gtk)] private static extern void gtk_window_set_default_size(IntPtr window, int width, int height);
    [DllImport(Gtk)] private static extern void gtk_window_set_icon_name(IntPtr window, string name);
    [DllImport(Gtk)] private static extern void gtk_window_set_position(IntPtr window, int position);
    [DllImport(Gtk)] private static extern void gtk_window_set_modal(IntPtr window, int modal);
    [DllImport(Gtk)] private static extern void gtk_window_set_transient_for(IntPtr window, IntPtr parent);

    [DllImport(Gtk)] private static extern IntPtr gtk_box_new(int orientation, int spacing);
    [DllImport(Gtk)] private static extern void gtk_box_pack_start(IntPtr box, IntPtr child, bool expand, bool fill, uint padding);
    [DllImport(Gtk)] private static extern void gtk_box_pack_end(IntPtr box, IntPtr child, bool expand, bool fill, uint padding);
    [DllImport(Gtk)] private static extern IntPtr gtk_separator_new(int orientation);
    [DllImport(Gtk)] private static extern void gtk_container_add(IntPtr container, IntPtr widget);

    [DllImport(Gtk)] private static extern IntPtr gtk_label_new(string? text);
    [DllImport(Gtk)] private static extern void gtk_label_set_markup(IntPtr label, string markup);
    [DllImport(Gtk)] private static extern void gtk_label_set_line_wrap(IntPtr label, int wrap);
    [DllImport(Gtk)] private static extern void gtk_label_set_line_wrap_mode(IntPtr label, int mode);
    [DllImport(Gtk)] private static extern void gtk_label_set_xalign(IntPtr label, float align);
    [DllImport(Gtk)] private static extern void gtk_label_set_selectable(IntPtr label, int selectable);
    [DllImport(Gtk)] private static extern void gtk_label_set_max_width_chars(IntPtr label, int chars);

    [DllImport(Gtk)] private static extern IntPtr gtk_button_new_with_label(string label);
    [DllImport(Gtk)] private static extern IntPtr gtk_entry_new();
    [DllImport(Gtk)] private static extern IntPtr gtk_entry_get_text(IntPtr entry);
    [DllImport(Gtk)] private static extern void gtk_entry_set_text(IntPtr entry, string text);
    [DllImport(Gtk)] private static extern void gtk_entry_set_placeholder_text(IntPtr entry, string text);

    [DllImport(Gtk)] private static extern IntPtr gtk_scrolled_window_new(IntPtr hAdjustment, IntPtr vAdjustment);
    [DllImport(Gtk)] private static extern void gtk_scrolled_window_set_policy(IntPtr scrolled, int hPolicy, int vPolicy);
    [DllImport(Gtk)] private static extern IntPtr gtk_scrolled_window_get_vadjustment(IntPtr scrolled);
    [DllImport(Gtk)] private static extern double gtk_adjustment_get_upper(IntPtr adjustment);
    [DllImport(Gtk)] private static extern double gtk_adjustment_get_page_size(IntPtr adjustment);
    [DllImport(Gtk)] private static extern void gtk_adjustment_set_value(IntPtr adjustment, double value);

    [DllImport(Gtk)] private static extern IntPtr gtk_spinner_new();
    [DllImport(Gtk)] private static extern void gtk_spinner_start(IntPtr spinner);
    [DllImport(Gtk)] private static extern void gtk_spinner_stop(IntPtr spinner);
    [DllImport(Gtk)] private static extern IntPtr gtk_expander_new(string label);
    [DllImport(Gtk)] private static extern void gtk_expander_set_expanded(IntPtr expander, int expanded);
    [DllImport(Gtk)] private static extern IntPtr gtk_clipboard_get(IntPtr atom);
    [DllImport(Gtk)] private static extern void gtk_clipboard_set_text(IntPtr clipboard, string text, int length);

    [DllImport(Gtk)] private static extern IntPtr gtk_dialog_new();
    [DllImport(Gtk)] private static extern IntPtr gtk_dialog_add_button(IntPtr dialog, string text, int responseId);
    [DllImport(Gtk)] private static extern IntPtr gtk_dialog_get_content_area(IntPtr dialog);
    [DllImport(Gtk)] private static extern int gtk_dialog_run(IntPtr dialog);

    [DllImport(Gtk)] private static extern IntPtr gtk_css_provider_new();
    [DllImport(Gtk)] private static extern int gtk_css_provider_load_from_data(IntPtr provider, string data, nint length, IntPtr error);
    [DllImport(Gtk)] private static extern IntPtr gtk_widget_get_style_context(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_style_context_add_class(IntPtr context, string name);
    [DllImport(Gtk)] private static extern void gtk_style_context_add_provider_for_screen(IntPtr screen, IntPtr provider, uint priority);

    [DllImport(Gtk)] private static extern void gtk_widget_show(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_show_all(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_hide(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_destroy(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_set_sensitive(IntPtr widget, int sensitive);
    [DllImport(Gtk)] private static extern void gtk_widget_set_size_request(IntPtr widget, int width, int height);
    [DllImport(Gtk)] private static extern void gtk_widget_set_halign(IntPtr widget, int align);
    [DllImport(Gtk)] private static extern void gtk_widget_grab_focus(IntPtr widget);
    [DllImport(Gtk)] private static extern void gtk_widget_set_margin_start(IntPtr widget, int margin);
    [DllImport(Gtk)] private static extern void gtk_widget_set_margin_end(IntPtr widget, int margin);
    [DllImport(Gtk)] private static extern void gtk_widget_set_margin_top(IntPtr widget, int margin);
    [DllImport(Gtk)] private static extern void gtk_widget_set_margin_bottom(IntPtr widget, int margin);

    [DllImport(Gdk)] private static extern IntPtr gdk_screen_get_default();
    [DllImport(Gdk)] private static extern IntPtr gdk_atom_intern(string atomName, int onlyIfExists);

    [DllImport(GObject, CharSet = CharSet.Ansi)]
    private static extern ulong g_signal_connect_data(
        IntPtr instance,
        string signal,
        IntPtr handler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [DllImport(Glib)] private static extern uint g_idle_add(IntPtr function, IntPtr data);
}
