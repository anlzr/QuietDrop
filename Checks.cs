#if LOOPTEST
using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
sealed partial class QuietDrop {
    void RunTests() {
        var s=new State { Mode=WindowsMode, Radio="off" };
        if(s.Reached(WindowsMode))throw new Exception("Missing WLAN");
        s.Wifi=true;
        if(!s.Reached(WindowsMode) || s.Reached(AirMode))throw new Exception("Windows mode");
        s.Retained=true;
        if(s.Reached(WindowsMode))throw new Exception("Retained radio");
        s=new State { Mode=AirMode, Radio="on", Changing=true };
        if(s.Reached(AirMode))throw new Exception("Transition");
        s.Changing=false;
        if(!s.Reached(AirMode) || s.Reached(WindowsMode))throw new Exception("AirDrop mode");
        incoming.Add("test"); RefreshStatus();
        if(windowsButton.Enabled || !InUse)throw new Exception("Incoming transfer lock");
        incoming.Clear(); RefreshStatus();
        if(!windowsButton.Enabled || InUse)throw new Exception("Incoming transfer unlock");
        if(!IsAirDrop(0x4c,5) || IsAirDrop(0x4c,6) || IsAirDrop(0x66,5))throw new Exception("BLE");
        File.WriteAllText("zone-test.txt","local"); SetZone(Path.GetFullPath("zone-test.txt")); if(Verify("zone-test.txt"))throw new Exception("Hash"); int step=0;
        var test=new Timer{Interval=300};
        test.Tick+=delegate {
            if(step==0 && targets.Items.Count>0 && File.Exists("go")) {
                var files=new[]{Path.GetFullPath("Проект.txt"),Path.GetFullPath("Фото.png")};
                SelectFiles(files); targets.SelectedIndex=0;
                using(var bmp=new Bitmap(panel.Width,panel.Height)) {
                    panel.DrawToBitmap(bmp,new Rectangle(0,0,panel.Width,panel.Height));
                    bmp.Save("window.png",System.Drawing.Imaging.ImageFormat.Png);
                }
                step++;
                if(!send.Enabled){Log("SEND DISABLED");return;}
                send.PerformClick();
            } else if(step==1 && transfer==null) {
                Log("OUTBOUND "+hint.Text);
                step++;
                if(progress.Value!=1000)return;
                SelectFiles(new[]{Path.GetFullPath("Проект.txt")});
                send.PerformClick();
            } else if(step==2 && transfer==null) {
                Log("DECLINE "+hint.Text);
                step++; test.Stop(); ExitThread();
            }
        };
        test.Start();
    }
}
#endif
