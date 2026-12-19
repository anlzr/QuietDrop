// SPDX-License-Identifier: GPL-2.0-only
// Per-user receiver for NekoDrop v3.5.0. See README.md for upstream sources.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Map = System.Collections.Generic.Dictionary<string,object>;
using Timer = System.Windows.Forms.Timer;

sealed partial class QuietDrop : ApplicationContext {
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string Neko = FindNeko();
#if LOOPTEST
    static readonly string Home = Environment.CurrentDirectory;
#else
    static readonly string Home = Path.Combine(Local,"QuietDrop Share");
#endif
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    string inbox, serviceId;
    Process engine;
    readonly Control dispatcher = new Control();
    readonly Timer monitor = new Timer { Interval=3000 };
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength=4194304, RecursionLimit=20 };
    readonly Dictionary<string,Offer> offers = new Dictionary<string,Offer>();
    readonly HashSet<string> incoming = new HashSet<string>();
    bool ready, closing, receiving;
    DateTime launched;
    bool yielding=false;
    DateTime lastTransfer = DateTime.MinValue;
    static string Downloads() {
        Guid id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        IntPtr p;
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p));
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }
    static void Log(string s) {
        try {
            string path=Path.Combine(Home,"receiver.log");
            if(File.Exists(path) && new FileInfo(path).Length>131072) File.WriteAllText(path,"");
            File.AppendAllText(path,DateTime.Now.ToString("s")+" "+s+Environment.NewLine,Utf8);
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
    static bool DesktopRunning() {
        Mutex m;
        if(!Mutex.TryOpenExisting(@"Local\nekodrop-ui",out m)) return false;
        m.Dispose(); return true;
    }
    static string Field(Map m,string key) {
        object o; return m.TryGetValue(key,out o) ? Convert.ToString(o) : "";
    }
    QuietDrop(bool background) {
        IntPtr handle=dispatcher.Handle;
        inbox=Downloads();
        serviceId=Guid.NewGuid().ToString("N").Substring(0,12);
        try {
            string cfg=Path.Combine(Local,@"nekodrop\settings.json");
            string id=Field(json.Deserialize<Map>(File.ReadAllText(cfg)),"ServiceId");
            if(Regex.IsMatch(id,@"\A[0-9a-fA-F]{12}\z")) serviceId=id;
        } catch(Exception) { Log("New discovery ID"); }
#if LOOPTEST
        inbox=Path.Combine(Environment.CurrentDirectory,"inbox");
        mode=AirMode;
#endif
        BuildWindow();
        if(!background) OpenPanel();
        monitor.Tick += delegate { Tick(); };
        monitor.Start(); Tick();
    }
    void Tick() {
        try {
            if(closing) return;
            if(showRequest.WaitOne(0)) OpenPanel();
#if !LOOPTEST
            if(setupBusy) return;
            if(switching)return;
            if(DesktopRunning() || !HasEngine()) {
                yielding=DesktopRunning();
                if(engine!=null && transfer==null && offers.Count==0 && (DateTime.UtcNow-lastTransfer).TotalSeconds>8) EndEngine();
                RefreshStatus();
                return;
            }
            if(yielding) { yielding=false; Log("Desktop closed"); }
            ProbeMode(false);
            if(!AirEnabled && !InUse) {
                if(engine!=null)EndEngine();
                RefreshStatus();
                return;
            }
#endif
            if(engine!=null && engine.HasExited) EndEngine();
            if(engine==null) StartEngine();
            if(engine!=null && !ready && DateTime.UtcNow-launched>TimeSpan.FromSeconds(25)) EndEngine();
#if !LOOPTEST
            CheckRadio();
            if(panel.Visible || transfer!=null || offers.Count>0) Touch();
#endif
            RefreshStatus();
        } catch(Exception e) { Log("Restart: "+e.GetType().Name); EndEngine(); RefreshStatus(); }
    }
    void StartEngine() {
        Directory.CreateDirectory(inbox);
        string args="airdrop --name \""+Environment.MachineName+"\" --outdir \""+inbox.TrimEnd('\\')+(inbox.Length==3?"\\\\":"")+"\"";
#if LOOPTEST
        args+=" --loopback --port 28776 --peer [::1]:28777 --keys \""+Path.Combine(Environment.CurrentDirectory,"keys-r")+"\"";
#else
        listening=true; onDemand=true; lastCheck=-30000; ControlRadio("client-open");
#endif
        var si=new ProcessStartInfo(Path.Combine(Neko,"nekodrop-engine.exe"),args) {
            WorkingDirectory=Neko, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardOutputEncoding=Utf8, StandardErrorEncoding=Utf8
        };
        si.EnvironmentVariables["NEKODROP_SERVICE_ID"]=serviceId;
        si.EnvironmentVariables["NEKODROP_PRESERVE_TIMESTAMPS"]="1";
        #if !LOOPTEST
        si.EnvironmentVariables["NEKODROP_BLE_STANDBY"]="1";
#endif
        launched=DateTime.UtcNow;
        var child=new Process {StartInfo=si};
        child.OutputDataReceived += delegate(object sender,DataReceivedEventArgs e) {
            if(e.Data==null) return;
            try { dispatcher.BeginInvoke((Action)delegate {
                if(child==engine && !closing) OnEvent(e.Data);
            }); } catch(InvalidOperationException) {}
        };
        child.ErrorDataReceived += delegate {};
        child.Start();
        engine=child; ready=false;
        child.BeginErrorReadLine(); child.BeginOutputReadLine();
        Log("Engine "+child.Id);
    }
    void EndEngine() {
        Process child=engine; engine=null; ready=false;
        listening=false; StopWatch(); receiving=false;
        if(transfer!=null) FinishSend("Связь прервалась. Проверьте получателя.");
        ClearPeers();
        foreach(Offer form in new List<Offer>(offers.Values)) form.Withdraw();
        offers.Clear(); incoming.Clear();
        if(child==null) return;
        try {
            if(!child.HasExited) {
                child.StandardInput.WriteLine("{\"do\":\"quit\"}");
                child.StandardInput.Close();
                if(!child.WaitForExit(3500)) child.Kill();
            }
        } catch(Exception e) { Log("Stop: "+e.GetType().Name); }
        finally { child.Dispose(); }
    }
    void Answer(string id,bool accept) {
        if(!ready || engine==null) return;
        try {
            Command(new { @do="answer",id=id,accept=accept });
            if(accept) {lastTransfer=DateTime.UtcNow; incoming.Add(id);}
            RefreshStatus();
        } catch(Exception e) { Log("Response: "+e.GetType().Name); }
    }
    void OnEvent(string line) {
        try {
            Map m=json.Deserialize<Map>(line);
            string id=Field(m,"id"), kind=Field(m,"event");
            switch(kind) {
                case "ready":
                    ready=Object.Equals(m["ask"],true) && Field(m,"protocol")=="1" &&
                        string.Equals(Field(m,"folder").TrimEnd('\\'),inbox.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
                    if(!ready) { Log("Configuration mismatch"); EndEngine(); }
                    else {
                        Log("Confirm each transfer, folder "+inbox);
                        if(panel.Visible) Search(true);
                        RefreshStatus();
                    }
                    break;
                case "peer": case "peer_gone": case "send": HandleSender(kind,id,m); break;
                case "link": if(!Object.Equals(m["up"],true)) { receiving=false; ClearPeers(); } break;
                case "receiving": receiving=Object.Equals(m["on"],true); RefreshStatus(); Log("Receiving "+Field(m,"on")+" port "+Field(m,"port")); break;
                case "asked":
                    if(!ready || !Object.Equals(m["waits"],true)) { EndEngine(); return; }
                    if(offers.Count>=3 || offers.ContainsKey(id)) { Answer(id,false); return; }
                    var form=new Offer(m);
                    offers.Add(id,form);
                    RefreshStatus();
                    form.Decide=delegate(bool yes) {
                        if(offers.Remove(id)) Answer(id,yes);
                    };
                    int slot=0;
                    foreach(var existing in offers.Values) if(existing!=form) slot|=1<<existing.Slot;
                    form.Present((slot&1)==0 ? 0 : (slot&2)==0 ? 1 : 2);
                    break;
                case "answered":
                    Offer old;
                    if(offers.TryGetValue(id,out old)) { offers.Remove(id); old.Withdraw(); }
                    if(Field(m,"how")!="accepted")incoming.Remove(id);
                    RefreshStatus(); Log("Answer "+Field(m,"how")); break;
                case "incoming": incoming.Add(id); lastTransfer=DateTime.UtcNow; Touch(); break;
                case "stored": case "lost": incoming.Remove(id); RefreshStatus(); Log(kind); break;
                case "fatal": case "error": Log(kind); break;
            }
        } catch(Exception e) { Log("Event: "+e.GetType().Name); }
    }
    protected override void ExitThreadCore() {
        closing=true; monitor.Stop(); if(tray!=null) {tray.Visible=false; tray.Dispose();} EndEngine(); dispatcher.Dispose(); Log("Stopped"); base.ExitThreadCore();
    }
    sealed class Offer : Form {
        public int Slot;
        public Action<bool> Decide;
        readonly Timer expiry=new Timer { Interval=120000 };
        readonly Stopwatch age=Stopwatch.StartNew();
        readonly Button accept, decline;
        readonly float zoom;
        bool done;
        protected override bool ShowWithoutActivation { get {return true;} }
        protected override CreateParams CreateParams {
            get { var p=base.CreateParams; p.ExStyle|=0x80; return p; }
        }
        int D(int n) { return (int)Math.Round(n*zoom); }
        public static string Plain(string value) {
            value=Regex.Replace(value??"", @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"," ").Trim();
            return value.Length>100 ? value.Substring(0,65)+"…"+value.Substring(value.Length-28) : value;
        }
        Label Line(string value,int y,int width,float size,Color color,bool bold) {
            var l=new Label {Text=value, UseMnemonic=false, ForeColor=color, Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),
                AutoEllipsis=true, TextAlign=ContentAlignment.MiddleLeft, Bounds=new Rectangle(D(18),D(y),D(width),D(24))};
            Controls.Add(l); return l;
        }
        Button Choice(string text,int x,bool primary) {
            var b=new Button {Text=text,FlatStyle=FlatStyle.Flat, Cursor=Cursors.Hand,
                Font=new Font("Segoe UI",10,FontStyle.Regular),BackColor=primary?Color.FromArgb(86,65,194):Color.FromArgb(233,235,243),
                ForeColor=primary?Color.White:Color.FromArgb(34,35,48),Bounds=new Rectangle(D(x),D(105),D(164),D(36))};
            b.FlatAppearance.BorderSize=0;
            b.Click+=delegate { if(!primary || age.ElapsedMilliseconds>=600) Finish(primary); };
            Controls.Add(b); return b;
        }
        public Offer(Map m) {
            using(Graphics g=Graphics.FromHwnd(IntPtr.Zero)) zoom=g.DpiX/96f;
            AutoScaleMode=AutoScaleMode.None; Text="AirDrop"; ShowInTaskbar=false;
            FormBorderStyle=FormBorderStyle.None; StartPosition=FormStartPosition.Manual;
            BackColor=Color.FromArgb(250,250,253); TopMost=true; ClientSize=new Size(D(374),D(158));
            string sender=Plain(Field(m,"sender"));
            if(sender=="") sender="Неизвестное устройство";
            var files=(System.Collections.IList)m["files"];
            int count=files.Count;
            string title=count==0?"Ссылка":Plain(Field((Map)files[0],"name"));
            int links; int.TryParse(Field(m,"links"),out links);
            if(count+links>1) title="("+ (count+links) +") "+title;
            long bytes;
            string size=long.TryParse(Field(m,"total"),out bytes)&&bytes>0 ? (bytes>=1048576 ? (bytes/1048576.0).ToString("0.#")+" МБ" : Math.Ceiling(bytes/1024.0)+" КБ") : "";
            Line("AirDrop",10,130,10,Color.FromArgb(86,65,194),true);
            var sl=Line(size,10,182,9,Color.DimGray,false); sl.Left=D(174); sl.TextAlign=ContentAlignment.MiddleRight;
            Line(sender,36,338,11,Color.FromArgb(28,29,39),true);
            Line(title,63,338,10,Color.FromArgb(62,66,79),false);
            decline=Choice("Отклонить",18,false); accept=Choice("Принять",192,true);
            CancelButton=decline; ActiveControl=decline;
            expiry.Tick+=delegate { Finish(false); };
            FormClosing+=delegate { if(!done) {done=true; Decide(false);} };
            FormClosed+=delegate { expiry.Dispose(); };
        }
        public void Present(int slot) {
            Slot=slot;
            Rectangle area=Screen.PrimaryScreen.WorkingArea;
            Location=new Point(area.Right-Width-D(16),area.Bottom-(Height+D(12))*(slot+1));
            expiry.Start();
#if LOOPTEST
            // Exercise the real event handlers without displaying a test prompt.
            Opacity=0;
            if(!Controls[3].Text.Equals("Фото 1234.jpg")) throw new Exception("Bad file label");
            var test=new Timer {Interval=800};
            test.Tick+=delegate {
                test.Dispose();
                if(!done) using(var bmp=new Bitmap(Width,Height)) {
                    DrawToBitmap(bmp,ClientRectangle);
                    bmp.Save("notification.png",System.Drawing.Imaging.ImageFormat.Png);
                }
                if(!done) (File.Exists(Path.Combine(Environment.CurrentDirectory,"allow-test"))?accept:decline).PerformClick();
            };
            test.Start();
#endif
            Show();
        }
        public void Withdraw() { done=true; Close(); }
        void Finish(bool yes) { if(done) return; done=true; Decide(yes); Close(); }
    }
}
