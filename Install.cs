// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Установка QuietDrop")]
[assembly: AssemblyVersion("1.2.0.0")]
static class Install {
    const string Name="QuietDrop 1.2";
    const string Old="04D9888923AB7EB7569D27C1E97CBD28D6391606E0B1D87E0F680C9E7FE61F3E";
    static string Hash(string path) {
        using(var sha=SHA256.Create())using(var file=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
    }
    static bool Running() {
        Mutex m;
        if(!Mutex.TryOpenExisting(@"Local\QuietDrop.Share",out m) && !Mutex.TryOpenExisting(@"Local\QuietDrop.Receiver.3",out m))return false;
        m.Dispose();return true;
    }
    [STAThread] static int Main(string[] args) {
        bool interactive=args.Length==0;
        if(!interactive && (args.Length!=1 || args[0]!="--update-existing"))return 2;
        Application.EnableVisualStyles();
        try {
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QuietDrop Share");
            string file=Path.Combine(dir,"QuietDrop.exe");
            if(!interactive && !File.Exists(file))return 3;
            if(interactive && MessageBox.Show("Установить QuietDrop 1.2 для текущего пользователя и создать ярлык на рабочем столе?\n\nЕсли у вас стоит версия 1.1, она обновится. Настройка автозапуска сохранится.",
                Name,MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)return 0;
            while(Running()) {
                if(!interactive || MessageBox.Show("Дождитесь окончания передачи. Нажмите правой кнопкой на значок QuietDrop у часов и выберите «Выйти». Затем нажмите «Повторить».",
                    Name,MessageBoxButtons.RetryCancel,MessageBoxIcon.Information)!=DialogResult.Retry)return 4;
            }
            Directory.CreateDirectory(dir);
            string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
            try {
                using(var data=Assembly.GetExecutingAssembly().GetManifestResourceStream("QuietDrop.exe"))
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))data.CopyTo(output);
                string hash=Hash(temp);
                if(File.Exists(file)) {
                    string current=Hash(file);
                    if(current!=hash) {
                        if(current!=Old)throw new IOException("В папке установлена другая версия QuietDrop. Она оставлена без изменений.");
                        File.Replace(temp,file,Path.Combine(dir,"QuietDrop-1.1-"+Guid.NewGuid().ToString("N").Substring(0,8)+".bak"));
                    }
                } else File.Move(temp,file);
                if(Hash(file)!=hash)throw new IOException("Проверка файла после установки не пройдена.");
            } finally {if(File.Exists(temp))File.Delete(temp);}
            try {
                string link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"QuietDrop.lnk");
                if(!File.Exists(link)) {
                    dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic shortcut=shell.CreateShortcut(link);
                    shortcut.TargetPath=file;shortcut.WorkingDirectory=dir;shortcut.Description="Wi-Fi Windows и AirDrop";shortcut.Save();
                }
            } catch(Exception) {if(interactive)MessageBox.Show("Не удалось создать ярлык. Папка программы "+dir,Name);}
            Process.Start(new ProcessStartInfo(file){UseShellExecute=true,WorkingDirectory=dir});
            return 0;
        } catch(Exception e) {if(interactive)MessageBox.Show(e.Message,Name,MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
    }
}
