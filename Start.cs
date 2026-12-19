// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("QuietDrop")]
[assembly: AssemblyDescription("QuietDrop for Windows · AirDrop and Bluetooth")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyProduct("QuietDrop")]

sealed partial class QuietDrop {
    static EventWaitHandle showRequest;
    bool setupBusy;
    const string Url="https://github.com/zheznanohana/nekodrop/releases/download/v3.5.0/nekodrop-3.5.0-setup.exe";
    const string Hash="99816537EC1BFC5496FAB9B7A65A9051C58EB066ED256D07F3B92C2E1901C2A4";
    const string StartupName="QuietDrop Share";
    static string FindNeko() {
        string image=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\NekoDropService","ImagePath","") as string;
        if(!string.IsNullOrEmpty(image)) {
            int end=image.IndexOf("nekodrop-engine.exe",StringComparison.OrdinalIgnoreCase);
            if(end>0) {
                string dir=Environment.ExpandEnvironmentVariables(image.Substring(0,end).TrimStart('"').TrimEnd('\\'));
                if(Path.IsPathRooted(dir) && !dir.StartsWith(@"\\"))return dir;
            }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"nekodrop");
    }
    static bool HasEngine() {
        return File.Exists(Path.Combine(Neko,"nekodrop-engine.exe")) &&
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\NekoDropService","ImagePath",null)!=null;
    }
    void Bluetooth() {
        string exe=Path.Combine(Environment.SystemDirectory,"fsquirt.exe");
        if(!File.Exists(exe)){ MessageBox.Show(panel,"В этой версии Windows мастер Bluetooth недоступен.");return;}
        using(var dialog=new Form{Text="Обмен по Bluetooth",Font=panel.Font,FormBorderStyle=FormBorderStyle.FixedDialog,
            StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,
            ClientSize=new System.Drawing.Size(Px(404),Px(154))}) {
            dialog.Controls.Add(new Label{Text="Для сопряжённых устройств с обменом файлами по Bluetooth. Для iPhone используйте AirDrop.",
                Bounds=new System.Drawing.Rectangle(Px(20),Px(10),Px(364),Px(74)),TextAlign=System.Drawing.ContentAlignment.MiddleLeft});
            for(int i=0;i<2;i++) dialog.Controls.Add(new Button{Text=i==0?"Получить":"Отправить",
                Bounds=new System.Drawing.Rectangle(Px(20+188*i),Px(92),Px(176),Px(40)),DialogResult=i==0?DialogResult.Yes:DialogResult.No});
            var result=dialog.ShowDialog(panel);
            if(result==DialogResult.Yes || result==DialogResult.No)
                try {Process.Start(exe,result==DialogResult.Yes?"-receive":"-send");} catch(Exception e){MessageBox.Show(panel,e.Message);}
        }
    }
    static string AutoCmd(){return "\""+Path.Combine(Home,"QuietDrop.exe")+"\" --background";}
    static bool StartupEnabled() {
        return (Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,StartupName,"") as string)==AutoCmd();
    }
    void ChangeStartup() {
        try {
            using(var run=Registry.CurrentUser.CreateSubKey(RunKey)) {
                if(auto.Checked) {
                    if(!HasEngine()) {MessageBox.Show(panel,"Сначала настройте AirDrop.");return;}
                    if(run.GetValue(StartupName)!=null && !StartupEnabled()) throw new IOException("Запись автозапуска уже занята.");
                    string original=run.GetValue("nekodrop") as string;
                    string standard="\""+Path.Combine(Neko,"nekodrop.exe")+"\" --background";
                    if(original!=null && !original.Equals(standard,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Сначала выключите автозапуск в параметрах NekoDrop.");
                    if(MessageBox.Show(panel,"Скопировать QuietDrop в локальную папку приложений и включить запуск при входе? "+
                        "Если загрузка интерфейса NekoDrop включена, она будет приостановлена до снятия этой галочки.",
                        "Автозапуск",MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
                    string dest=Path.Combine(Home,"QuietDrop.exe");
                    if(!string.Equals(dest,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)) File.Copy(Application.ExecutablePath,dest,true);
                    run.SetValue(StartupName,AutoCmd());
                    if(original!=null) {
                        File.WriteAllText(Path.Combine(Home,"restore-ui.flag"),"1");
                        run.DeleteValue("nekodrop",false);
                    }
                } else if(StartupEnabled()) {
                    run.DeleteValue(StartupName,false);
                    string marker=Path.Combine(Home,"restore-ui.flag");
                    if(File.Exists(marker)) {
                        string original=Path.Combine(Neko,"nekodrop.exe");
                        if(File.Exists(original) && run.GetValue("nekodrop")==null) run.SetValue("nekodrop","\""+original+"\" --background");
                        File.Delete(marker);
                    }
                }
            }
        } catch(Exception e) { MessageBox.Show(panel,e.Message,"Автозапуск"); }
        finally {auto.Checked=StartupEnabled();}
    }
    static bool Verify(string path) {
        using(var sha=SHA256.Create()) using(var stream=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")==Hash;
    }
    // Framework file APIs can reject alternate data stream names. Keep the
    // Internet zone on the downloaded installer for the Windows shell.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint sharing,IntPtr security,uint creation,uint attributes,IntPtr template);
    static void SetZone(string file) {
        using(var handle=CreateFileW(file+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,128,IntPtr.Zero)) {
            if(handle.IsInvalid) throw new IOException("Не удалось сохранить метку загрузки Windows.");
            using(var output=new FileStream(handle,FileAccess.Write)) {
                var bytes=Utf8.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl="+Url+"\r\n");
                output.Write(bytes,0,bytes.Length);
            }
        }
    }
    async void SetupAir() {
        if(setupBusy)return;
        if(HasEngine()) {
            MessageBox.Show(panel,"Завершите NekoDrop через меню его значка в трее. QuietDrop подхватит приём сам. Если включён автозапуск NekoDrop, отключите его в параметрах программы.","QuietDrop");
            return;
        }
        if(!Environment.Is64BitOperatingSystem || Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")!="AMD64" ||
            Convert.ToInt32(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","0"))<19041) {
            MessageBox.Show(panel,"Для AirDrop нужна Windows 10 версии 2004 или новее либо Windows 11 на x64.");return;
        }
        if(MessageBox.Show(panel,"Скачать с GitHub и открыть установщик NekoDrop 3.5.0 (21 МБ)? QuietDrop проверит SHA-256. У NekoDrop тестовая подпись.\n\n"+
            "Для AirDrop нужны совместимый адаптер Wi-Fi и Bluetooth. Установщик потребует права администратора, добавит службу, локальный доверенный сертификат, драйвер и правила брандмауэра. Возможен разрыв Wi-Fi.\n\n"+
            "В конце установки снимите галочку запуска NekoDrop. Либо закройте его через значок в трее.",
            "Настройка AirDrop",MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
        string folder=Path.Combine(Path.GetTempPath(),"QuietDrop-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(folder,"nekodrop-3.5.0-setup.exe");
        setupBusy=true; setup.Enabled=false;
        try {
            Directory.CreateDirectory(folder);
            setup.Text="Загрузка NekoDrop…";
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            using(var client=new WebClient()) {
                client.Headers[HttpRequestHeader.UserAgent]="QuietDrop/1.2";
                client.DownloadProgressChanged+=delegate(object sender,DownloadProgressChangedEventArgs a){setup.Text="Загрузка NekoDrop  "+a.ProgressPercentage+"%";};
                await client.DownloadFileTaskAsync(new Uri(Url),file);
            }
            if(!Verify(file))throw new IOException("Контрольная сумма установщика не совпадает. Запуск отменён.");
            SetZone(file);
            setup.Text="Дождитесь установки…";
            using(var p=Process.Start(new ProcessStartInfo(file,"/NORESTART /LANG=ru /TASKS=desktop"){UseShellExecute=true,WorkingDirectory=folder})) {
                await Task.Run((Action)p.WaitForExit);
                if(p.ExitCode!=0) throw new IOException("Установка не завершена. Код "+p.ExitCode);
            }
            Neko=FindNeko();
            if(!HasEngine()) throw new IOException("Не найдена служба NekoDrop. Проверьте совместимость адаптера.");
            hint.Text="Включите Wi-Fi и Bluetooth. Для автозапуска поставьте галочку ниже.";
        } catch(Exception e) { MessageBox.Show(panel,e.Message,"Настройка AirDrop"); }
        finally {
            try {File.Delete(file); Directory.Delete(folder,false);} catch(Exception) {}
            setupBusy=false; setup.Enabled=true; Tick();
        }
    }
    [STAThread] static int Main(string[] args) {
        try {
            SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if(args.Length==1 && args[0]=="--source") {
                using(var save=new SaveFileDialog{FileName="QuietDrop-source.zip",Filter="ZIP|*.zip"}) {
                    if(save.ShowDialog()==DialogResult.OK) using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("Source.zip"))
                        using(var output=File.Create(save.FileName)) source.CopyTo(output);
                }
                return 0;
            }
            bool bg=args.Length==1 && args[0]=="--background";
            if(!bg && args.Length!=0)return 2;
            bool first;
#if LOOPTEST
            string key=@"Local\QuietDrop.LoopTest";
#else
            string key=@"Local\QuietDrop.Share";
            Mutex receiver;
            if(Mutex.TryOpenExisting(@"Local\QuietDrop.Receiver.3",out receiver)) {
                receiver.Dispose();
                if(!bg) MessageBox.Show("Уже работает предыдущий QuietDrop. Перед запуском этой версии завершите предыдущую.","QuietDrop");
                return 0;
            }
#endif
            using(var single=new Mutex(false,key,out first))
            using(showRequest=new EventWaitHandle(false,EventResetMode.AutoReset,key+".Show")) {
                if(!first){if(!bg)showRequest.Set();return 0;}
                Directory.CreateDirectory(Home);
                var app=new QuietDrop(bg);
#if LOOPTEST
                app.RunTests();
#endif
                Application.Run(app);
            }
            return 0;
        } catch(Exception e) {
#if LOOPTEST
            Console.Error.WriteLine(e);
#else
            MessageBox.Show(e.Message,"QuietDrop");
#endif
            return 1;
        }
    }
}
