// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class QuietDrop {
    const string WindowsMode="off", AirMode="concurrent";
    Button windowsButton,airButton;
    Label modeNote;
    ToolStripMenuItem windowsMenu,airMenu;
    bool switching,changing,radioError,hasWifi;
#if !LOOPTEST
    bool checking;
#endif
    string mode="",modeError="";
    int modeRevision;
    long nextProbe;
    bool InUse { get {return transfer!=null || offers.Count!=0 || incoming.Count!=0;} }
    bool AirEnabled { get {return !switching && !changing && !radioError && (mode==AirMode || mode=="ondemand");} }

    void BuildModes() {
        windowsButton=Btn("Wi-Fi Windows",24,62,208,38,delegate {SwitchMode(WindowsMode);});
        airButton=Btn("AirDrop",240,62,208,38,delegate {SwitchMode(AirMode);});
        windowsButton.Tag=windowsButton.Text; airButton.Tag=airButton.Text;
        modeNote=TextAt("",24,103,424,39,9.5f,Muted);
    }
    void AddModeMenu(ContextMenuStrip menu) {
        windowsMenu=new ToolStripMenuItem("Вернуть Wi-Fi Windows",null,delegate {SwitchMode(WindowsMode);});
        airMenu=new ToolStripMenuItem("Включить AirDrop",null,delegate {SwitchMode(AirMode);});
        menu.Items.Add(windowsMenu); menu.Items.Add(airMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Opening+=delegate {RefreshStatus(); ProbeMode(true);};
    }
    static void PaintMode(Button b,bool active,bool enabled) {
        b.BackColor=active?Purple:Pale;
        b.ForeColor=active?Color.White:Purple;
        b.Text=(active?"✓  ":"")+(string)b.Tag;
        b.Enabled=active || enabled;
        b.Cursor=active?Cursors.Default:Cursors.Hand;
        b.TabStop=!active;
    }
    void ShowMode(bool available) {
        bool busy=switching || changing;
        bool windows=available && !busy && mode==WindowsMode && hasWifi;
        bool air=available && AirEnabled && mode==AirMode;
        bool enabled=available && !busy && !InUse && mode!="";
        PaintMode(windowsButton,windows,enabled);
        PaintMode(airButton,air,enabled);
        string note=yielding?"Закройте окно NekoDrop через его меню у часов.":
            !available?"Сначала настройте AirDrop кнопкой ниже.":
            modeError!=""?modeError:busy?"Переключаю адаптер…":
            InUse?"Режим можно сменить после передачи файлов.":
            windows?"AirDrop выключен. Для передачи выберите AirDrop. Кнопка Wi-Fi в Windows временно исчезнет.":
            mode==WindowsMode?"Windows пока не видит адаптер. Нажмите «Wi-Fi Windows», чтобы повторить.":
            radioError?"AirDrop не запустился. Повторите или верните Wi-Fi Windows.":
            air?"Для подключения к обычной сети выберите «Wi-Fi Windows». Приём AirDrop отключится.":
            mode=="ondemand"?"В NekoDrop включён режим по запросу. Выберите нужный режим выше.":
            "Проверяю состояние адаптера…";
        modeNote.Text=note;
        modeNote.ForeColor=(modeError!="" || radioError) && !busy?Color.Firebrick:Muted;
        if(tray==null)return;
        windowsMenu.Checked=windows; airMenu.Checked=air;
        windowsMenu.Enabled=enabled && !windows; airMenu.Enabled=enabled && !air;
        tray.Text="QuietDrop · "+(busy?"Переключение…":windows?"Wi-Fi Windows":air?"AirDrop":status.Text);
    }
    static Map ReadRadio(NamedPipeClientStream pipe) {
        pipe.Connect(1200);
        uint pid;
        if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid))throw new IOException();
        using(var p=Process.GetProcessById((int)pid))
            if(p.SessionId!=0 || !p.ProcessName.Equals("nekodrop-engine",StringComparison.OrdinalIgnoreCase))throw new IOException();
        var read=new StreamReader(pipe,Utf8).ReadLineAsync();
        if(!read.Wait(2000) || read.Result==null)throw new IOException();
        return new JavaScriptSerializer().Deserialize<Map>(read.Result);
    }
    sealed class State {
        public string Mode,Radio;
        public bool Changing,Wifi,Retained;
        public bool Reached(string target) {
            return Mode==target && !Changing && (target==WindowsMode
                ? Radio=="off" && !Retained && Wifi : Radio=="on");
        }
    }
    // Enumerate the interfaces Windows can actually use, excluding virtual Wi-Fi filters.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct WlanInfo {
        public Guid id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string description;
        public int state;
    }
    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version,IntPtr reserved,out uint negotiated,out IntPtr client);
    [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr client,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr ptr);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr client,IntPtr reserved);
    static bool WindowsWifi(bool connectedOnly) {
        IntPtr client,list;
        uint version;
        if(WlanOpenHandle(2,IntPtr.Zero,out version,out client)!=0)return connectedOnly;
        try {
            if(WlanEnumInterfaces(client,IntPtr.Zero,out list)!=0)return connectedOnly;
            try {
                int count=Marshal.ReadInt32(list);
                for(int i=0;i<count;i++) {
                    var p=IntPtr.Add(list,8+i*Marshal.SizeOf(typeof(WlanInfo)));
                    var info=(WlanInfo)Marshal.PtrToStructure(p,typeof(WlanInfo));
                    if(!connectedOnly || (info.state!=0 && info.state!=4))return true;
                }
                return false;
            } finally { WlanFreeMemory(list); }
        } finally { WlanCloseHandle(client,IntPtr.Zero); }
    }
    static State RequestMode(string target) {
        using(var pipe=new NamedPipeClientStream(".","nekodrop",PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)) {
            var m=ReadRadio(pipe);
            var s=new State {Mode=Field(m,"effectiveMode"),Radio=Field(m,"radio"),
                Changing=Field(m,"modeChanging")=="True",Retained=Field(m,"stationRetained")=="True"};
            if(s.Mode=="") s.Mode=Field(m,"mode");
            if(s.Mode=="")throw new IOException();
            if(s.Mode==WindowsMode)s.Wifi=WindowsWifi(false);
            if(target==null || s.Reached(target))return s;
            if(s.Changing)throw new IOException();
            string cmd=target==AirMode?"{\"do\":\"client-open\"}\n{\"do\":\"mode\",\"mode\":\"concurrent\"}\n":
                "{\"do\":\"mode\",\"mode\":\"off\"}\n{\"do\":\"stop\"}\n";
            byte[] data=Utf8.GetBytes(cmd);
            pipe.Write(data,0,data.Length); pipe.Flush();
            return s;
        }
    }
    void ApplyMode(State s) {
        bool wasAir=AirEnabled;
        mode=s.Mode; hasWifi=s.Wifi && !s.Retained;
        changing=s.Changing; radioError=s.Radio=="error";
        modeError="";
        if(!AirEnabled && !InUse && engine!=null)EndEngine();
        if(!wasAir && AirEnabled && ready && panel.Visible)Search(true);
        RefreshStatus();
    }
    async void ProbeMode(bool force) {
#if !LOOPTEST
        if(checking || switching || closing || yielding || setupBusy || !HasEngine() ||
            (!force && bleClock.ElapsedMilliseconds<nextProbe))return;
        checking=true;
        int revision=modeRevision;
        try {
            var s=await Task.Run(()=>RequestMode(null));
            if(!closing && revision==modeRevision)ApplyMode(s);
        } catch(Exception) {
            if(!closing && revision==modeRevision) {
                modeError="Нет ответа от NekoDrop. Проверяю связь со службой…";
                RefreshStatus();
            }
        } finally {
            checking=false;
            nextProbe=bleClock.ElapsedMilliseconds+(panel.Visible || changing || modeError!=""?2000:12000);
        }
#else
        await Task.FromResult(0);
#endif
    }
    async void SwitchMode(string target) {
        if(closing || switching || changing || setupBusy || yielding || InUse || mode=="" ||
            (target==WindowsMode && mode==WindowsMode && hasWifi) || (target==AirMode && mode==AirMode && AirEnabled))return;
        if(target==AirMode) {
            bool warn=true;
            try {warn=WindowsWifi(true);} catch(Exception) {}
            if(warn && MessageBox.Show(panel.Visible?panel:null,
                "Подключение по Wi-Fi прервётся. Чтобы восстановить его, выберите «Wi-Fi Windows» в QuietDrop.\n\nВключить AirDrop?",
                "QuietDrop",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        if(InUse || closing || switching || changing || yielding)return;
        switching=true; modeRevision++; modeError="";
        RefreshStatus();
        try {
            if(engine!=null)EndEngine();
            var watch=Stopwatch.StartNew();
            var s=await Task.Run(()=>RequestMode(target));
            while(!closing && !s.Reached(target) && watch.ElapsedMilliseconds<35000) {
                await Task.Delay(650);
                s=await Task.Run(()=>RequestMode(null));
                if(s.Radio=="error" && !s.Changing && s.Mode==target)break;
            }
            if(closing)return;
            switching=false;
            ApplyMode(s);
            if(!s.Reached(target))modeError="Не удалось подтвердить переключение. Проверьте режим и повторите.";
        } catch(Exception ex) {
            Log("Mode: "+ex.GetType().Name);
            modeError="Не удалось переключить адаптер. Проверьте службу NekoDrop.";
        } finally {
            switching=false;
            if(!closing) {
                nextProbe=bleClock.ElapsedMilliseconds+5000;
                Tick();
                if(modeError!="" && !panel.Visible)OpenPanel();
            }
        }
    }
}
