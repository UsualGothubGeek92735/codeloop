using System.Text;

namespace ScriptGPT;

public static class SerialTools
{
    public static IEnumerable<Tool> Build()
    {
        string ListPorts()
        {
            if (OperatingSystem.IsWindows())
            {
                var result = Exec.Capture(
                    "powershell",
                    new[] { "-NoProfile", "-Command", "[System.IO.Ports.SerialPort]::GetPortNames()" });
                var value = result.Stdout.Trim();
                return value.Length == 0 ? "No serial ports found." : value;
            }

            var patterns = OperatingSystem.IsMacOS()
                ? new[] { "cu.*", "tty.usb*" }
                : new[] { "ttyUSB*", "ttyACM*", "ttyS*" };
            var ports = patterns
                .SelectMany(pattern => Directory.Exists("/dev") ? Directory.GetFiles("/dev", pattern) : Array.Empty<string>())
                .Distinct()
                .OrderBy(path => path)
                .ToArray();
            return ports.Length == 0
                ? "No serial ports found."
                : string.Join(Environment.NewLine, ports);
        }

        string Send(ToolArgs args)
        {
            var port = args.RequireString("port");
            var data = args.RequireString("data");
            var baudrate = Math.Clamp(args.GetInt("baudrate", 115200), 50, 4_000_000);
            var readTimeout = Math.Clamp(args.GetInt("read_timeout_ms", 1000), 0, 30000);

            if (!System.Text.RegularExpressions.Regex.IsMatch(port, @"^[A-Za-z0-9_./:\\-]+$"))
                throw new ToolException("port contains unsupported characters");

            if (OperatingSystem.IsWindows())
            {
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(data));
                var script =
                    "$data=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encoded + "'));" +
                    $"$p=New-Object System.IO.Ports.SerialPort '{port}',{baudrate};" +
                    $"$p.ReadTimeout={readTimeout};$p.Open();$p.Write($data);Start-Sleep -Milliseconds 100;" +
                    "$r='';if($p.BytesToRead -gt 0){$r=$p.ReadExisting()};$p.Close();Write-Output \"response:$r\"";
                var result = Exec.Capture("powershell", new[] { "-NoProfile", "-Command", script });
                if (result.Code != 0)
                    throw new ToolException($"serial error: {result.Stderr.Trim()}");
                return $"Sent {data.Length} chars to {port} at {baudrate} baud. {result.Stdout.Trim()}";
            }

            var temp = Path.GetTempFileName();
            try
            {
                File.WriteAllText(temp, data);
                var sttyFlag = OperatingSystem.IsMacOS() ? "-f" : "-F";
                var time = Math.Max(1, readTimeout / 100);
                var script =
                    $"stty {sttyFlag} '{port}' {baudrate} raw -echo min 0 time {time} && " +
                    $"cat '{temp}' > '{port}' && sleep 0.1 && cat '{port}'";
                var result = Exec.Capture(
                    "/bin/sh",
                    new[] { "-c", script },
                    timeoutMs: Math.Max(3000, readTimeout + 5000));
                if (result.Code != 0 && result.Stderr.Trim().Length > 0)
                    throw new ToolException($"serial error: {result.Stderr.Trim()}");
                return
                    $"Sent {data.Length} chars to {port} at {baudrate} baud. " +
                    $"Response: {result.Stdout}";
            }
            finally
            {
                try { File.Delete(temp); } catch { /* ignore */ }
            }
        }

        return new[]
        {
            new Tool(
                "serial_list",
                "List serial ports (for Arduino, Raspberry Pi Pico, ESP32 and other hardware).",
                new Dictionary<string, string>(),
                _ => ListPorts()),
            new Tool(
                "serial_send",
                "Send text over a serial port to connected hardware and read the response.",
                new Dictionary<string, string>
                {
                    ["port"] = "str (e.g. COM3 or /dev/ttyUSB0)",
                    ["data"] = "str",
                    ["baudrate"] = "int = 115200",
                    ["read_timeout_ms"] = "int = 1000",
                },
                Send,
                Dangerous: true),
        };
    }
}
