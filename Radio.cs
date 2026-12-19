// SPDX-License-Identifier: GPL-2.0-only
// Adapted from nekodrop v3.5.0: win-platform/src/ble/wake.rs and gpui/src/radio.rs.
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Security.Principal;
using System.Web.Script.Serialization;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;
using Map = System.Collections.Generic.Dictionary<string,object>;

sealed partial class QuietDrop {
    BluetoothLEAdvertisementWatcher watcher;
    readonly Stopwatch bleClock=Stopwatch.StartNew();
    long lastBeacon=-15000;
    long lastTouch=-5000;
    long lastCheck=-30000;
    int busyRadio;
    volatile bool onDemand;
    volatile bool listening;
    static bool IsAirDrop(ushort company, byte kind) {
        return company==0x004C && kind==5;
    }
    void Seen(BluetoothLEAdvertisementWatcher source,BluetoothLEAdvertisementReceivedEventArgs evt) {
        try {
            if(!listening || !onDemand) return;
            foreach(var m in evt.Advertisement.ManufacturerData) {
                if(m.CompanyId!=0x004C || m.Data.Length==0) continue;
                using(var data=DataReader.FromBuffer(m.Data)) {
                    if(!IsAirDrop(m.CompanyId,data.ReadByte())) continue;
                }
                long old=Interlocked.Read(ref lastBeacon), now=bleClock.ElapsedMilliseconds;
                if(now-old>=15000 && Interlocked.CompareExchange(ref lastBeacon,now,old)==old)
                    ControlRadio("wake");
                return;
            }
        } catch(Exception) { /* An advertisement may disappear with the adapter. */ }
    }
    void StopWatch() {
        var old=watcher; watcher=null;
        if(old!=null) try { old.Received-=Seen; old.Stop(); } catch(Exception) {}
    }
    void CheckRadio() {
        if(!listening || bleClock.ElapsedMilliseconds-lastCheck<30000) return;
        lastCheck=bleClock.ElapsedMilliseconds;
        ControlRadio("status");
        try {
            if(!onDemand) { StopWatch(); return; }
            if(watcher!=null && watcher.Status==BluetoothLEAdvertisementWatcherStatus.Started) return;
            StopWatch();
            watcher=new BluetoothLEAdvertisementWatcher();
            watcher.ScanningMode=BluetoothLEScanningMode.Passive;
            watcher.Received+=Seen;
            watcher.Start();
        } catch(Exception e) { StopWatch(); Log("BLE: "+e.GetType().Name); }
    }
    void Touch() {
        long now=bleClock.ElapsedMilliseconds;
        if(onDemand && now-lastTouch>=5000) { lastTouch=now; ControlRadio("touch"); }
    }
    void ControlRadio(string action) {
        if(Interlocked.Exchange(ref busyRadio,1)!=0) return;
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                using(var pipe=new NamedPipeClientStream(".","nekodrop",PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)) {
                    var snapshot=ReadRadio(pipe);
                    if(!listening)return;
                    string mode=Field(snapshot,"effectiveMode");
                    if(mode=="") mode=Field(snapshot,"mode");
                    onDemand=mode=="ondemand";
                    if(action=="status" && onDemand && searching && Field(snapshot,"radio")=="off")action="active";
                    if(action=="status" || mode=="off" || (action!="client-open" && !onDemand)) return;
                    string cmd=action=="wake" ? "{\"do\":\"wake\",\"fromBle\":true,\"retry\":false}" :
                        action=="active" ? "{\"do\":\"wake\",\"fromBle\":false,\"retry\":false}" :
                        "{\"do\":\""+action+"\"}";
                    if(action=="client-open" && onDemand && searching)
                        cmd+="\n{\"do\":\"wake\",\"fromBle\":false,\"retry\":false}";
                    byte[] data=Utf8.GetBytes(cmd+"\n");
                    pipe.Write(data,0,data.Length);
                }
            } catch(Exception e) { Log("Radio: "+e.GetType().Name); }
            finally { Interlocked.Exchange(ref busyRadio,0); }
        });
    }
}
