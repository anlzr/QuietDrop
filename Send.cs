// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class QuietDrop {
    sealed class Peer {
        public string id,target,name;
        public override string ToString(){return name;}
    }
    Form panel;
    NotifyIcon tray=null;
    ComboBox targets;
    Label status,hint,selection,detail;
    Button send,choose,reset,rescan,setup;
    ProgressBar progress;
    CheckBox auto;
    string[] paths=new string[0];
    string transfer;
    volatile bool searching;
    static readonly Color Ink=Color.FromArgb(29,31,53), Muted=Color.FromArgb(81,87,111),
        Purple=Color.FromArgb(83,63,193), Pale=Color.FromArgb(235,233,251);
    float unit;
    int Px(int n){return (int)Math.Round(n*unit);}
    T Put<T>(T c,int x,int y,int w,int h) where T:Control {
        c.Bounds=new Rectangle(Px(x),Px(y),Px(w),Px(h)); panel.Controls.Add(c); return c;
    }
    Label TextAt(string text,int x,int y,int width,int h,float size,Color c,bool bold=false) {
        return Put(new Label{Text=text,UseMnemonic=false,ForeColor=c,TextAlign=ContentAlignment.MiddleLeft,
            Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),AutoEllipsis=true},x,y,width,h);
    }
    Button Btn(string caption,int x,int y,int w,int h,Action click,bool primary=false) {
        var b=Put(new Button{Text=caption,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            BackColor=primary?Purple:Pale,ForeColor=primary?Color.White:Purple,UseVisualStyleBackColor=false},x,y,w,h);
        b.FlatAppearance.BorderSize=0; b.Click+=delegate {click();}; return b;
    }
    void BuildWindow() {
        using(var g=Graphics.FromHwnd(IntPtr.Zero)) unit=g.DpiX/96f;
        panel=new Form{Text="QuietDrop",Font=new Font("Segoe UI",10),AutoScaleMode=AutoScaleMode.None,
            StartPosition=FormStartPosition.CenterScreen,BackColor=Color.White,ForeColor=Ink,MaximizeBox=false,
            FormBorderStyle=FormBorderStyle.FixedSingle,ClientSize=new Size(Px(472),Px(547)),
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath),AllowDrop=true};
        TextAt("QuietDrop",22,13,170,40,18,Ink,true);
        status=TextAt("",190,19,260,32,9,Muted); status.TextAlign=ContentAlignment.MiddleRight;
        BuildModes();
        selection=TextAt("Перетащите файлы сюда",24,153,284,28,12,Ink,true);
        detail=TextAt("Можно выбрать несколько файлов",24,183,280,23,9,Muted);
        choose=Btn("Выбрать…",318,160,130,38,Pick);
        TextAt("Получатель AirDrop",24,236,250,27,10,Ink,true);
        targets=Put(new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Standard,
            IntegralHeight=true,MaxDropDownItems=7},24,268,282,32);
        targets.SelectedIndexChanged+=delegate{CanSend();};
        rescan=Btn("Обновить",318,265,130,33,delegate {Search(true);});
        setup=Btn("Настроить AirDrop",24,265,424,35,SetupAir,true);
        hint=TextAt("На iPhone включите AirDrop «Для всех на 10 минут».",24,305,424,43,9.5f,Muted);
        progress=Put(new ProgressBar{Maximum=1000},24,354,424,6);
        send=Btn("Отправить",24,376,280,42,SendOrCancel,true);
        reset=Btn("Очистить",318,376,130,42,delegate{SelectFiles(new string[0]);});
        Btn("Bluetooth…",24,436,130,36,Bluetooth);
        Btn("Загрузки",171,436,130,36,delegate{
            try { Directory.CreateDirectory(inbox); Process.Start(new ProcessStartInfo(inbox){UseShellExecute=true}); }
            catch(Exception e) { MessageBox.Show(panel,e.Message); }
        });
        Btn("Выйти",318,436,130,36,Quit);
        auto=Put(new CheckBox{Text="Запускать при входе в Windows",Checked=StartupEnabled(),ForeColor=Muted,AutoSize=false},24,484,360,29);
        auto.Click+=delegate{ChangeStartup();};
        TextAt("Закрытие окна сохраняет режим. Значок остаётся у часов.",24,512,424,22,9,Muted);
        panel.DragEnter+=delegate(object o,DragEventArgs e) {
            e.Effect=transfer==null && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;};
        panel.DragDrop+=delegate(object o,DragEventArgs e) {
            if(transfer==null) SelectFiles(e.Data.GetData(DataFormats.FileDrop) as string[]);};
        panel.FormClosing+=delegate(object o,FormClosingEventArgs e) {
            if(!closing && e.CloseReason==CloseReason.UserClosing) {
                e.Cancel=true; if(setupBusy)return;
                panel.Hide(); if(transfer==null) Search(false);
            }
        };
#if LOOPTEST
        panel.Opacity=0;
#else
        var menu=new ContextMenuStrip();
        AddModeMenu(menu);
        menu.Items.Add("Открыть QuietDrop",null,delegate {OpenPanel();});
        menu.Items.Add("Bluetooth…",null,delegate {Bluetooth();});
        menu.Items.Add("Выйти",null,delegate {Quit();});
        tray=new NotifyIcon{Icon=panel.Icon,Text="QuietDrop",ContextMenuStrip=menu,Visible=true};
        tray.MouseClick+=delegate(object o,MouseEventArgs e){if(e.Button==MouseButtons.Left) OpenPanel();};
#endif
        RefreshStatus();
    }
    void OpenPanel() {
        searching=true;
        panel.Show(); panel.WindowState=FormWindowState.Normal; panel.Activate();
        ProbeMode(true);
        if(ready && AirEnabled) Search(true);
    }
    void Quit() {
        if(setupBusy || switching)return;
        if((InUse || (DateTime.UtcNow-lastTransfer).TotalSeconds<5) &&
            MessageBox.Show(panel,"Прервать передачу и выйти?","QuietDrop",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        ExitThread();
    }
    void RefreshStatus() {
        if(closing || setupBusy) return;
        bool missing=!HasEngine();
        setup.Visible=missing || yielding;
        setup.Text=yielding && !missing?"Как включить QuietDrop?":"Настроить AirDrop";
        targets.Visible=rescan.Visible=!setup.Visible;
        rescan.Enabled=AirEnabled && ready && transfer==null;
        status.Text=missing?"AirDrop не настроен":yielding?"Открыт NekoDrop":
            switching || changing?"Переключение…":mode==WindowsMode?"AirDrop выключен":
            radioError?"Ошибка адаптера":receiving?"●  Приём включён":
            ready && onDemand?"Ожидание по Bluetooth":ready?"Ожидание адаптера Wi-Fi":"Подключение…";
        status.ForeColor=receiving && AirEnabled?Color.FromArgb(9,115,91):Muted;
        ShowMode(!missing && !yielding);
        if(!AirEnabled && !InUse && !missing && !yielding)
            hint.Text="Для поиска устройств включите AirDrop вверху окна.";
        CanSend();
    }
    void Pick() {
        using(var d=new OpenFileDialog{Multiselect=true,Title="Файлы для AirDrop",CheckFileExists=true,RestoreDirectory=true})
            if(d.ShowDialog(panel)==DialogResult.OK) SelectFiles(d.FileNames);
    }
    void SelectFiles(string[] files) {
        if(files==null || transfer!=null)return;
        try {
            var input=files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(input.Any(f=>!File.Exists(f))) {hint.Text="Выберите файлы. Папку можно сначала упаковать в ZIP.";return;}
            long total=input.Sum(f=>new FileInfo(f).Length);
            paths=input;
            selection.Text=paths.Length==0?"Перетащите файлы сюда":paths.Length==1?Path.GetFileName(paths[0]):"Файлов выбрано: "+paths.Length;
            detail.Text=paths.Length==0?"Можно выбрать несколько файлов":SizeText(total)+(paths.Length>1?"  ·  "+Path.GetFileName(paths[0])+" и другие":"");
            progress.Value=0; hint.Text="Выберите устройство и нажмите «Отправить».";
            CanSend();
        } catch(Exception) {hint.Text="Не удалось прочитать файл. Выберите его заново.";}
    }
    static string SizeText(long n) {return n>=1073741824?(n/1073741824.0).ToString("0.##")+" ГБ":
        n>=1048576?(n/1048576.0).ToString("0.#")+" МБ":Math.Ceiling(n/1024.0)+" КБ";}
    void CanSend() {
        bool free=transfer==null;
        targets.Enabled=free && AirEnabled; choose.Enabled=free; reset.Enabled=free && paths.Length>0;
        send.Enabled=!free || (AirEnabled && paths.Length>0 && targets.SelectedItem is Peer && ready && receiving && !yielding);
        send.Text=free?"Отправить":"Отменить передачу";
    }
    bool Command(object cmd) {
        if(!ready || engine==null) return false;
        try {
            byte[] data=Utf8.GetBytes(json.Serialize(cmd)+"\n");
            engine.StandardInput.BaseStream.Write(data,0,data.Length);
            engine.StandardInput.BaseStream.Flush(); return true;
        } catch(Exception) {return false;}
    }
    void ClearPeers(){targets.Items.Clear(); targets.SelectedIndex=-1; CanSend();}
    void Search(bool on) {
        searching=on;
        if(!on) ClearPeers();
        if(!ready)return;
#if !LOOPTEST
        if(on && onDemand) ControlRadio("active");
#endif
        Command(new { @do="look",on=on });
        if(on && transfer==null && targets.Items.Count==0)
            hint.Text="Ищу устройства рядом. На iPhone включите AirDrop «Для всех на 10 минут».";
    }
    void SendOrCancel() {
        if(transfer!=null) {
            Command(new { @do="cancel",id=transfer }); return;
        }
        var p=targets.SelectedItem as Peer;
        if(!AirEnabled || p==null || paths.Length==0 || !ready || !receiving || yielding) return;
        if(!paths.All(File.Exists)) {hint.Text="Файл перемещён или удалён. Выберите его заново.";return;}
        transfer=Guid.NewGuid().ToString("N"); progress.Value=0; RefreshStatus();
        hint.Text="Ждём подтверждения от «"+p.name+"»…";
        if(!Command(new { @do="send",id=transfer,peer=p.target,files=paths })) FinishSend("Не удалось начать передачу.");
    }
    void FinishSend(string message) {
        transfer=null; hint.Text=message; RefreshStatus();
        if(!panel.Visible) Search(false);
    }
    void HandleSender(string kind,string id,Map m) {
        if(kind=="send") {
            if(id!=transfer) return;
            string state=Field(m,"state");
            if(state=="sending") {
                long n,total; long.TryParse(Field(m,"done"),out n); long.TryParse(Field(m,"total"),out total);
                progress.Value=total<=0?0:(int)Math.Max(0,Math.Min(1000,1000.0*n/total));
                hint.Text="Передача  ·  "+SizeText(n)+" из "+SizeText(total);
            } else if(state=="finishing") hint.Text="Завершаю передачу…";
            else if(state=="sent") {progress.Value=1000; FinishSend("Отправлено.");}
            else if(state=="declined" || state=="refused") FinishSend("Получатель отклонил передачу.");
            else if(state=="cancelled") FinishSend("Отправка отменена.");
            else if(state=="failed") FinishSend("Не удалось отправить. Проверьте устройство и обновите список.");
            return;
        }
        if(!panel.Visible || id=="") return;
        Peer old=targets.Items.Cast<Peer>().FirstOrDefault(p=>p.id==id);
        string target=Field(m,"targetId");
        if(kind=="peer" && old!=null && old.target==target) return;
        if(old!=null) {if(targets.SelectedItem==old)targets.SelectedIndex=-1;targets.Items.Remove(old);}
        if(kind=="peer" && target!="" && targets.Items.Count<100) {
            string name=Offer.Plain(Field(m,"name"));
            if(name=="") name="Устройство";
            string model=Offer.Plain(Field(m,"model"));
            targets.Items.Add(new Peer{id=id,target=target,name=name+(model.Length==0?"":"  ·  "+model)});
            if(transfer==null && targets.SelectedIndex<0)hint.Text="Выберите получателя из списка и нажмите «Отправить».";
        }
        CanSend();
    }
}
