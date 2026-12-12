// WG-Easy Desktop: a one-click launcher for the local wg-easy web UI.
//
// It maps desktop-app\runtime to a spare drive letter (wg-easy keeps its data
// in \etc\wireguard on the current drive), starts the bundled server on
// 127.0.0.1 only, and shows it in an app-style Edge or Chrome window. Closing
// that window stops the server. Built with the .NET Framework's own csc.exe,
// so it is written in C# 5.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WG-Easy Desktop")]
[assembly: AssemblyProduct("WG-Easy Desktop")]
[assembly: AssemblyDescription("Runs the wg-easy web UI locally in its own window")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace WgEasyDesktop
{
    static class Paths
    {
        public static readonly string ExeDir = Path.GetDirectoryName(Application.ExecutablePath);
        public static readonly string Root = Path.Combine(ExeDir, "desktop-app", "runtime");
        public static readonly string ServerEntry = Path.Combine(Root, @"server\index.mjs");
        public static readonly string DataDir = Path.Combine(Root, @"etc\wireguard");
        public static readonly string LogDir = Path.Combine(Root, "logs");
        public static readonly string LogFile = Path.Combine(LogDir, "server.log");
        public static readonly string ProfileDir = Path.Combine(Root, "browser");
        public static readonly string PortFile = Path.Combine(Root, "port.txt");
    }

    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool first;
            using (var mutex = new Mutex(true, @"Local\WgEasyDesktop", out first))
            {
                if (!first)
                {
                    OpenSecondWindow();
                    return;
                }
                if (!File.Exists(Paths.ServerEntry))
                {
                    MessageBox.Show(
                        "The app has not been built yet.\n\nRun desktop-app\\build.ps1 once, then open WG-Easy again.",
                        "WG-Easy", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.Run(new Launcher());
            }
        }

        // A second click opens another window on the server that is already running.
        static void OpenSecondWindow()
        {
            int port;
            string text = File.Exists(Paths.PortFile) ? File.ReadAllText(Paths.PortFile).Trim() : "";
            if (!int.TryParse(text, out port))
            {
                MessageBox.Show("WG-Easy is still starting. Try again in a moment.", "WG-Easy",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string browser = Browser.Find();
            if (browser != null)
            {
                Browser.OpenApp(browser, port);
            }
            else
            {
                Process.Start(Browser.Url(port));
            }
        }
    }

    static class Resources
    {
        public static Icon AppIcon(Size size)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                return new Icon(stream, size);
            }
        }

        public static Image Logo()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
            {
                return new Bitmap(Image.FromStream(stream));
            }
        }
    }

    static class Browser
    {
        public static string Url(int port)
        {
            return string.Format(CultureInfo.InvariantCulture, "http://127.0.0.1:{0}/", port);
        }

        public static string Find()
        {
            foreach (var name in new[] { "msedge.exe", "chrome.exe" })
            {
                string path = FromAppPaths(Registry.LocalMachine, name) ?? FromAppPaths(Registry.CurrentUser, name);
                if (path != null)
                {
                    return path;
                }
            }
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetEnvironmentVariable("ProgramW6432") ??
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new[]
            {
                Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
            };
            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        static string FromAppPaths(RegistryKey hive, string exe)
        {
            using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
            {
                if (key == null)
                {
                    return null;
                }
                var value = key.GetValue(null) as string;
                if (string.IsNullOrEmpty(value))
                {
                    return null;
                }
                value = value.Trim('"');
                return File.Exists(value) ? value : null;
            }
        }

        // A private profile keeps this window apart from the user's normal browsing.
        public static void OpenApp(string browser, int port)
        {
            Directory.CreateDirectory(Paths.ProfileDir);
            string localState = Path.Combine(Paths.ProfileDir, "Local State");
            if (!File.Exists(localState))
            {
                // Without background mode the browser exits when its last window closes.
                File.WriteAllText(localState, "{\"background_mode\":{\"enabled\":false}}");
            }
            var info = new ProcessStartInfo(browser, string.Format(CultureInfo.InvariantCulture,
                "--app={0} --user-data-dir=\"{1}\" --no-first-run --no-default-browser-check --window-size=1280,860",
                Url(port), Paths.ProfileDir));
            info.UseShellExecute = false;
            Process.Start(info);
        }

        // Main browser processes (not helpers) that use this app's profile.
        public static List<int> AppProcesses()
        {
            var pids = new List<int>();
            const string query =
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedge.exe' OR Name = 'chrome.exe'";
            using (var searcher = new ManagementObjectSearcher(query))
            using (var results = searcher.Get())
            {
                foreach (ManagementObject process in results)
                {
                    using (process)
                    {
                        var commandLine = process["CommandLine"] as string;
                        if (commandLine != null &&
                            commandLine.IndexOf(Paths.ProfileDir, StringComparison.OrdinalIgnoreCase) >= 0 &&
                            commandLine.IndexOf("--type=", StringComparison.Ordinal) < 0)
                        {
                            pids.Add(Convert.ToInt32(process["ProcessId"], CultureInfo.InvariantCulture));
                        }
                    }
                }
            }
            return pids;
        }

        public static void CloseAppWindows()
        {
            try
            {
                foreach (int pid in AppProcesses())
                {
                    try
                    {
                        using (var process = Process.GetProcessById(pid))
                        {
                            process.CloseMainWindow();
                            if (!process.WaitForExit(3000))
                            {
                                process.Kill();
                            }
                        }
                    }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            catch (ManagementException) { }
        }
    }

    static class Shell
    {
        public static string Run(string file, string arguments, out int exitCode)
        {
            var info = new ProcessStartInfo(file, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            using (var process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit();
                exitCode = process.ExitCode;
                return output;
            }
        }
    }

    // wg-easy stores data in \etc\wireguard on its working drive, so the
    // runtime folder becomes the root of a virtual drive while the app runs.
    static class VirtualDrive
    {
        public static string Map(string target)
        {
            int exitCode;
            string existing = Shell.Run("subst.exe", "", out exitCode);
            foreach (string line in existing.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // Lines look like "Z:\: => D:\VPN\desktop-app\runtime".
                int arrow = line.IndexOf("=>", StringComparison.Ordinal);
                if (arrow > 0 && SamePath(line.Substring(arrow + 2).Trim(), target))
                {
                    return line.Substring(0, 1);
                }
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var drive in DriveInfo.GetDrives())
            {
                used.Add(drive.Name.Substring(0, 1));
            }
            for (char letter = 'Z'; letter >= 'H'; letter--)
            {
                string name = letter.ToString();
                if (used.Contains(name) || Directory.Exists(name + @":\"))
                {
                    continue;
                }
                Shell.Run("subst.exe", name + ": \"" + target + "\"", out exitCode);
                if (exitCode == 0 && File.Exists(name + @":\server\index.mjs"))
                {
                    return name;
                }
            }
            throw new InvalidOperationException("No free drive letter is available for the app's data folder.");
        }

        public static void Unmap(string letter)
        {
            int exitCode;
            Shell.Run("subst.exe", letter + ": /d", out exitCode);
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    // Ends the server when the launcher ends, even if the launcher is killed.
    static class KillOnCloseJob
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);

        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static IntPtr job = IntPtr.Zero;

        public static void Attach(Process process)
        {
            if (job == IntPtr.Zero)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var limits = new ExtendedLimits();
                limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits)));
            }
            AssignProcessToJobObject(job, process.Handle);
        }
    }

    sealed class SplashForm : Form
    {
        readonly Label status;
        static readonly Color Accent = Color.FromArgb(138, 23, 28);

        public SplashForm(Image logo, Icon icon)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "WG-Easy";
            Icon = icon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 180);
            BackColor = Color.White;
            DoubleBuffered = true;

            var picture = new PictureBox();
            picture.Image = logo;
            picture.SizeMode = PictureBoxSizeMode.Zoom;
            picture.Bounds = new Rectangle(32, 40, 72, 72);

            var title = new Label();
            title.Text = "WireGuard Easy";
            title.Font = new Font("Segoe UI Semibold", 17F);
            title.ForeColor = Color.FromArgb(17, 24, 39);
            title.AutoSize = true;
            title.Location = new Point(120, 42);

            status = new Label();
            status.Text = "Starting...";
            status.Font = new Font("Segoe UI", 10F);
            status.ForeColor = Color.FromArgb(107, 114, 128);
            status.Bounds = new Rectangle(122, 82, 300, 24);

            var bar = new ProgressBar();
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 25;
            bar.Bounds = new Rectangle(32, 138, 376, 6);

            Controls.AddRange(new Control[] { picture, title, status, bar });
            ResumeLayout(false);
            PerformLayout();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return parameters;
            }
        }

        public void SetStatus(string text)
        {
            status.Text = text;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var brush = new SolidBrush(Accent))
            {
                e.Graphics.FillRectangle(brush, 0, 0, ClientSize.Width, (int)Math.Round(4 * CurrentDpi() / 96F));
            }
            using (var pen = new Pen(Color.FromArgb(229, 231, 235)))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }

        float CurrentDpi()
        {
            using (var graphics = CreateGraphics())
            {
                return graphics.DpiX;
            }
        }
    }

    sealed class Launcher : ApplicationContext
    {
        const int PreferredPort = 51821;

        readonly Control ui;
        readonly SplashForm splash;
        readonly Icon smallIcon;
        readonly ManualResetEvent quit = new ManualResetEvent(false);
        readonly object logLock = new object();

        NotifyIcon tray;
        Process server;
        StreamWriter log;
        string drive;
        string browser;
        int port;

        public Launcher()
        {
            smallIcon = Resources.AppIcon(SystemInformation.SmallIconSize);
            splash = new SplashForm(Resources.Logo(), Resources.AppIcon(SystemInformation.IconSize));
            ui = splash;
            splash.Show();
            splash.CreateControl();
            var worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Start();
        }

        void OnUi(Action action)
        {
            try
            {
                if (!ui.IsDisposed)
                {
                    ui.Invoke(action);
                }
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        void Status(string text)
        {
            OnUi(delegate { splash.SetStatus(text); });
        }

        void Run()
        {
            string error = null;
            try
            {
                Status("Looking for Node.js...");
                string node = FindNode();
                if (node == null)
                {
                    throw new InvalidOperationException(
                        "Node.js is required but was not found.\n\nInstall it from https://nodejs.org, then open WG-Easy again.");
                }
                browser = Browser.Find();

                Status("Preparing the data folder...");
                Directory.CreateDirectory(Paths.DataDir);
                drive = VirtualDrive.Map(Paths.Root);

                Status("Starting the local server...");
                port = ChoosePort();
                StartServer(node);
                if (!WaitUntilReady(TimeSpan.FromSeconds(60)))
                {
                    throw new InvalidOperationException(server.HasExited
                        ? "The WG-Easy server stopped while starting."
                        : "The WG-Easy server did not respond within 60 seconds.");
                }
                File.WriteAllText(Paths.PortFile, port.ToString(CultureInfo.InvariantCulture));

                Status("Opening the window...");
                OpenWindow();
                OnUi(delegate
                {
                    ShowTray();
                    splash.Hide();
                });
                error = WaitForClose();
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                Cleanup();
            }

            OnUi(delegate
            {
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                }
                splash.Hide();
                if (error != null)
                {
                    var answer = MessageBox.Show(error + "\n\nOpen the server log?", "WG-Easy",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                    if (answer == DialogResult.Yes && File.Exists(Paths.LogFile))
                    {
                        Process.Start("notepad.exe", "\"" + Paths.LogFile + "\"");
                    }
                }
                splash.Close();
                ExitThread();
            });
        }

        static string FindNode()
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string directory in path.Split(';'))
            {
                try
                {
                    string candidate = Path.Combine(directory.Trim().Trim('"'), "node.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException) { }
            }
            string pf = Environment.GetEnvironmentVariable("ProgramW6432") ??
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string installed = Path.Combine(pf, @"nodejs\node.exe");
            return File.Exists(installed) ? installed : null;
        }

        static int ChoosePort()
        {
            if (IsFree(PreferredPort))
            {
                return PreferredPort;
            }
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int chosen = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return chosen;
        }

        static bool IsFree(int candidate)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, candidate);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        void StartServer(string node)
        {
            Directory.CreateDirectory(Paths.LogDir);
            if (File.Exists(Paths.LogFile))
            {
                File.Copy(Paths.LogFile, Path.Combine(Paths.LogDir, "server.previous.log"), true);
            }
            log = new StreamWriter(Paths.LogFile, false, new UTF8Encoding(false));
            log.AutoFlush = true;

            var info = new ProcessStartInfo(node, @"server\index.mjs");
            info.WorkingDirectory = drive + @":\";
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.EnvironmentVariables["PORT"] = port.ToString(CultureInfo.InvariantCulture);
            // Listen on this computer only; the UI is never exposed to the network.
            info.EnvironmentVariables["HOST"] = "127.0.0.1";
            info.EnvironmentVariables["INSECURE"] = "true";
            info.EnvironmentVariables["NODE_ENV"] = "production";
            info.EnvironmentVariables["DEBUG"] = "Server,WireGuard,Database,CMD,Firewall";

            server = new Process();
            server.StartInfo = info;
            server.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { WriteLog(e.Data); };
            server.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { WriteLog(e.Data); };
            server.Start();
            KillOnCloseJob.Attach(server);
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();
        }

        void WriteLog(string line)
        {
            if (line == null)
            {
                return;
            }
            lock (logLock)
            {
                if (log != null)
                {
                    log.WriteLine(line);
                }
            }
        }

        bool WaitUntilReady(TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < timeout)
            {
                if (server.HasExited)
                {
                    return false;
                }
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(Browser.Url(port) + "api/setup/status");
                    request.Timeout = 1500;
                    request.Proxy = null;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            return true;
                        }
                    }
                }
                catch (WebException) { }
                Thread.Sleep(300);
            }
            return false;
        }

        void OpenWindow()
        {
            if (browser != null)
            {
                Browser.OpenApp(browser, port);
            }
            else
            {
                Process.Start(Browser.Url(port));
            }
        }

        // Returns an error message, or null when the user closed the app.
        string WaitForClose()
        {
            bool seen = false;
            int missing = 0;
            var clock = Stopwatch.StartNew();
            while (!quit.WaitOne(1000))
            {
                if (server.HasExited)
                {
                    return "The WG-Easy server stopped unexpectedly.";
                }
                if (browser == null)
                {
                    continue; // Default-browser mode: quit from the tray icon.
                }
                int count;
                try
                {
                    count = Browser.AppProcesses().Count;
                }
                catch (ManagementException)
                {
                    continue;
                }
                if (count > 0)
                {
                    seen = true;
                    missing = 0;
                }
                else if (seen && ++missing >= 2)
                {
                    return null;
                }
                else if (!seen && clock.Elapsed > TimeSpan.FromSeconds(30))
                {
                    browser = null; // The window could not be tracked; keep running until Quit.
                }
            }
            Browser.CloseAppWindows();
            return null;
        }

        void ShowTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open WG-Easy", null, delegate { OpenWindow(); });
            menu.Items.Add("Open data folder", null, delegate { Process.Start("explorer.exe", "\"" + Paths.Root + "\""); });
            menu.Items.Add("Open server log", null, delegate { Process.Start("notepad.exe", "\"" + Paths.LogFile + "\""); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { quit.Set(); });

            tray = new NotifyIcon();
            tray.Icon = smallIcon;
            tray.Text = "WG-Easy is running on " + Browser.Url(port);
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { OpenWindow(); };
            tray.Visible = true;
        }

        void Cleanup()
        {
            try
            {
                if (server != null && !server.HasExited)
                {
                    server.Kill();
                    server.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }

            lock (logLock)
            {
                if (log != null)
                {
                    log.Dispose();
                    log = null;
                }
            }
            if (drive != null)
            {
                VirtualDrive.Unmap(drive);
            }
            try
            {
                File.Delete(Paths.PortFile);
            }
            catch (IOException) { }
        }
    }
}
