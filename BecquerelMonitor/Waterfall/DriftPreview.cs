using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    internal sealed class DriftPreview:WaterfallAnalysisForm
    {
        internal static string T(string ru,string en)=>CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru"?ru:en;
        readonly string path;
        readonly Func<bool> current;
        readonly long first,last,count;
        internal Action<CancellationToken> ValidateSnapshot;
        FileStream held;
        DriftRead.Record d;
        DriftRead.Sample sample;
        DriftPath result;
        CancellationTokenSource cancel;
        int generation;
        DriftSurvey survey;
        bool closing,scopePending,exporting,committing,confirmStop;
        string lastMessage;
        GroupBox fileGroup;
        readonly DriftView view=new DriftView();
        readonly List<Button> energies=new List<Button>();
        readonly Label layerState=LabelFor(""),message=LabelFor(""),summary=LabelFor(""),range=LabelFor(""),state=LabelFor("");
        readonly CheckBox average=new CheckBox{Text=T("Усреднить карту","Average map"),AutoSize=true,Anchor=AnchorStyles.Left};
        readonly CheckBox selection=new CheckBox{AutoSize=true,Text=T("Только выделение БМ","BM selection only")};
        readonly Button run=ButtonFor("run",T("Анализировать всю запись","Analyze entire recording")),
            saveLayer=ButtonFor("saveLayer",T("Сохранить спектрограмму…","Save spectrogram…")),
            repeat=ButtonFor("repeat",T("Повторить чтение","Retry reading")),
            abort=ButtonFor("abort",T("Отменить","Cancel")),report=ButtonFor("report",T("Сохранить отчёт…","Save report…"));
        readonly CheckBox full=new CheckBox{AutoSize=true,Name="full",Text=T("Полный диапазон","Full range")};
        readonly ProgressBar progress=new ProgressBar{Width=245,Height=12};
        readonly TabControl tabs=new TabControl{Dock=DockStyle.Fill,Name="tabs",Padding=new Point(10,7)};
        readonly DriftPlot plot=new DriftPlot();
        string reportText="";
        readonly TableLayoutPanel compare=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        readonly CheckBox log=new CheckBox{Appearance=Appearance.Button,AutoSize=true,Text=T("Лог","Log"),Checked=true},
            delta=new CheckBox{Appearance=Appearance.Button,AutoSize=true,Text=T("Разность","Difference")};
        readonly System.Windows.Forms.Timer watcher=new System.Windows.Forms.Timer();
        static Button ButtonFor(string name,string text)=>new Button{Name=name,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Text=text,Padding=new Padding(6,2,6,2)};
        static Label LabelFor(string text)=>new Label{Text=text,AutoSize=true,UseMnemonic=false,Anchor=AnchorStyles.Left,Margin=new Padding(4,6,5,4)};
        static FlowLayoutPanel Bar(params Control[] controls){
            var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true,Margin=Padding.Empty};
            bar.Controls.AddRange(controls);return bar;
        }
        static TableLayoutPanel Stack(params Control[] controls){
            var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=controls.Length,Padding=new Padding(8)};
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<controls.Length;i++){
                panel.RowStyles.Add(i==controls.Length-1?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
                panel.Controls.Add(controls[i],0,i);
            }
            return panel;
        }
        void Tab(string title,Control body){var page=new TabPage(title);page.Controls.Add(body);tabs.TabPages.Add(page);}
        internal DriftPreview(string file,Func<bool> valid,long from,long through,long rows)
        {
            path=file;current=valid;first=from;last=through;count=rows;
            Name="DriftPreview";Text=T("Коррекция дрейфа · Просмотр","Drift correction · Preview")+"   |   "+Path.GetFileName(file);
            Font=SystemFonts.MessageBoxFont;AutoScaleMode=AutoScaleMode.Font;
            StartPosition=FormStartPosition.CenterParent;Size=new Size(1280,840);MinimumSize=new Size(960,600);
            BackColor=SystemColors.Control;

            var close=ButtonFor("close",T("Закрыть","Close"));close.Click+=(s,e)=>Close();
            var bar=Bar(log,delta);
            foreach(double energy in new[]{0d,32,85,238,352,609,1461,1764,2615}){
                double en=energy;
                var button=ButtonFor("peak"+en,en==0?T("Сбросить масштаб","Reset view"):en.ToString("0"));
                button.Click+=(s,e)=>plot.Zoom(en,en==0?double.MaxValue:en<110?50:Math.Max(75,en*.13));
                if(en>0)energies.Add(button);bar.Controls.Add(button);
            }
            var energyHint=LabelFor(T("Колесо или выделение — масштаб, ПКМ — сброс","Scroll or drag to zoom, right click to reset"));bar.Controls.Add(energyHint);
            var tools=Bar();
            var reset=ButtonFor("reset",T("Сбросить масштаб","Reset view"));
            reset.Click+=(s,e)=>view.Reset();
            full.CheckedChanged+=(s,e)=>{
                view.Full=plot.Full=full.Checked;
                view.Reset();plot.Zoom(0,double.MaxValue);
            };
            var k40=ButtonFor("k40","K-40");
            k40.Enabled=false;
            view.Changed+=()=>k40.Enabled=view.S?.D.P!=null&&view.Energy(1)>1461;
            k40.Click+=(s,e)=>{
                double span=view.Energy(1)-view.Energy(0);
                view.Zoom((1461-view.Energy(0))/span,(view.Y0+view.Y1)/2,550/span,view.Y1-view.Y0);
            };
            average.CheckedChanged+=(s,e)=>view.SetAverage(average.Checked);
            tools.Controls.AddRange(new Control[]{reset,k40,average,LabelFor(T("Выделение — масштаб. Цвет — имп./с на канал.","Drag to zoom. Color — CPS per channel."))});
            compare.ColumnStyles.Clear();
            compare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            compare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            compare.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            compare.Controls.Add(new DriftMap(view,false),0,0);compare.Controls.Add(new DriftMap(view,true),1,0);
            compare.Controls[1].Visible=false;
            compare.ColumnStyles[1].Width=0;
            Tab(T("Исходная","Original"),compare);
            Tab(T("Спектр","Spectrum"),Stack(bar,plot));
            var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,292));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var side=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,
                Dock=DockStyle.Fill,Padding=new Padding(0,5,0,4),Margin=Padding.Empty};
            GroupBox Group(string title,params Control[] children){
                var group=new GroupBox{Text=title,MinimumSize=new Size(268,0),AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                    Padding=new Padding(7,5,7,7),Margin=new Padding(3,2,3,4)};
                var body=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                    FlowDirection=FlowDirection.TopDown,WrapContents=false,Dock=DockStyle.Top,Margin=Padding.Empty};
                foreach(var c in children){
                    c.Margin=new Padding(3,3,3,3);
                    c.MaximumSize=new Size(246,0);
                    if(c is Button button){
                        button.MinimumSize=new Size(246,27);
                        button.Padding=Padding.Empty;
                        button.UseVisualStyleBackColor=true;
                    }
                    if(c is Label)c.MinimumSize=new Size(246,0);
                    body.Controls.Add(c);
                }
                group.Controls.Add(body);side.Controls.Add(group);return group;
            }
            var note=LabelFor(T("Экспериментальная коррекция общего дрейфа. Новый ASWF без истории коэффициентов. Исходник сохраняется.","Experimental common drift correction. New ASWF without gain history. Original retained."));
            var key=LabelFor(T("Серый — нет данных. Бежевый — частичное покрытие.","Gray: missing. Tan: partial."));
            Group(T("Коррекция дрейфа","Drift correction"),range,full,selection,run,repeat,state,summary,progress,abort,message);
            fileGroup=Group(T("Сохранение","Save"),saveLayer,report,layerState,note);
            var legend=Group(T("Обозначения","Map legend"),key);
            tabs.SelectedIndexChanged+=(s,e)=>legend.Visible=tools.Visible=tabs.SelectedIndex==0;
            close.MinimumSize=new Size(100,27);close.Anchor=AnchorStyles.Right;close.UseVisualStyleBackColor=true;
            close.Margin=new Padding(3,5,4,5);side.Controls.Add(close);
            Controls.Add(shell);shell.Controls.Add(Stack(tools,tabs),0,0);shell.Controls.Add(side,1,0);
            saveLayer.Click+=(s,e)=>SaveSpectrogram();
            repeat.Click+=(s,e)=>Work(0);
            selection.CheckedChanged+=(s,e)=>{
                if(survey!=null){
                    bool differs=selection.Checked?survey.L!=first||survey.R!=last+1:survey.L!=0||survey.R!=d.Count;
                    if(differs&&!scopePending)lastMessage=message.Text;
                    scopePending=differs;
                    message.Text=differs?T("На экране прежний расчёт. Запустите анализ для нового диапазона.","Previous result shown. Run analysis for the new range."):lastMessage??"";
                }
                UpdateScope();EnableButtons();
            };
            log.CheckedChanged+=(s,e)=>Display();delta.CheckedChanged+=(s,e)=>Display();
            run.Click+=(s,e)=>Work(2);
            abort.Click+=(s,e)=>{
                if(cancel==null||committing)return;
                if(exporting&&!confirmStop){
                    confirmStop=true;
                    abort.Text=T("Подтвердить остановку","Confirm stop");
                    layerState.Text=T("Нажмите ещё раз для остановки. Может остаться файл .partial.","Click again to stop. A .partial file may remain.");
                    return;
                }
                cancel.Cancel();abort.Enabled=false;
            };
            report.Click+=(s,e)=>Save();
            Shown+=(s,e)=>Work(0);
            watcher.Interval=900;
            watcher.Tick+=(s,e)=>{if(!exporting&&!current()){watcher.Stop();cancel?.Cancel();Close();}};
            FormClosing+=(s,e)=>{
                if(cancel==null)return;
                e.Cancel=true;
                if(exporting){
                    layerState.Text=T("Дождитесь сохранения ASWF. Окно пока останется открытым.","Please wait for the ASWF file to finish saving.");
                    return;
                }
                closing=true;cancel.Cancel();
            };
            EnableButtons();
        }
        protected override void Dispose(bool disposing){
            if(disposing){watcher.Dispose();held?.Dispose();}
            base.Dispose(disposing);
        }
        internal static bool IsSelection(long first,long last,long count)=>
            first>=0&&last>=first&&last<count&&(first>0||last<count-1);
        bool HasSelection=>IsSelection(first,last,count);
        string Span(int a,int b)=>d.Time(a,true)+" — "+d.Time(b-1);
        void UpdateScope(){
            if(d==null)return;
            range.Text=selection.Checked?T("Выделение · ","Selection · ")+Span((int)first,(int)last+1):
             T("Вся запись · ","Entire recording · ")+d.Count.ToString("N0")+T(" строк"," rows")+Environment.NewLine+Span(0,d.Count);
            if(survey!=null){
                string shown=survey.L==0&&survey.R==d.Count?T("Вся запись","Entire recording"):Span(survey.L,survey.R);
                range.Text=T("","")+shown;
                if(selection.Checked&&(survey.L!=first||survey.R!=last+1))
                    range.Text+=Environment.NewLine+T("К анализу: ","Next: ")+Span((int)first,(int)last+1);
            }
            run.Text=selection.Checked?T("Анализировать выделение","Analyze selection"):
                T("Анализировать всю запись","Analyze entire recording");
            if(survey!=null)run.Text=selection.Checked?T("Проверить выделение","Analyze selection"):T("Анализировать всю запись","Analyze entire recording");
        }
        void EnableButtons(){
            bool idle=cancel==null,ready=result?.G!=null;
            bool supported=d?.P!=null&&d.Channels==8192;
            selection.Visible=d!=null&&HasSelection;selection.Enabled=idle;
            layerState.Visible=!string.IsNullOrEmpty(layerState.Text);
            abort.Visible=progress.Visible=!idle;
            abort.Enabled=!idle&&!committing&&!cancel.IsCancellationRequested;
            abort.Text=exporting?(confirmStop?T("Подтвердить остановку","Confirm stop"):T("Остановить запись","Stop saving")):T("Отменить","Cancel");
            run.Visible=idle&&supported&&(survey==null||selection.Checked!=(survey.L>0||survey.R<count)||selection.Checked&&(survey.L!=first||survey.R!=last+1));
            repeat.Visible=idle&&d==null;
            saveLayer.Visible=ready&&!scopePending;saveLayer.Enabled=idle&&ready&&!scopePending;
            report.Visible=survey!=null;report.Enabled=idle&&survey!=null&&!scopePending;
            foreach(var b in energies)b.Enabled=d?.P!=null;
            fileGroup.Visible=survey!=null;
            delta.Enabled=ready;
        }
        void Display(){
            plot.Log=log.Checked;plot.Delta=delta.Checked;
            log.Enabled=!delta.Checked;plot.Invalidate();
        }
        void Init(){
            if(d.Count!=count)throw new DriftArchiveException("Changed");
            if(d.Count==0||d.Begin[0]==long.MinValue||d.End.Last()<=d.Begin[0]||
               Enumerable.Range(1,d.Count-1).Any(i=>d.End[i]<d.End[i-1]))throw new DriftArchiveException("Clock");
            UpdateScope();
            state.Text=T("Исходная спектрограмма","Original spectrogram");
            summary.Text=(sample.Exposure/3.6e9).ToString("F1")+T(" ч измерений"," h live time")+"   ·   "+sample.Sum.Sum().ToString("N0")+T(" имп."," counts");
            message.Text=d.P==null||d.Channels!=8192?Explain("Unsupported"):
                T("БМ оценит дрейф по доступным полосам относительно начала записи.",
                "BM estimates gain relative to the start of the recording.");

            full.Enabled=d.P!=null;reportText=message.Text;
            plot.Data=sample;plot.Zoom(0,double.MaxValue);plot.Log=log.Checked;
            view.Bind(sample,null);watcher.Start();
        }
        static string Explain(string id){
            switch(id){
                case "Read":return T("Проверка строк","Checking rows");
                case "Hash":return T("Проверка файла","Verifying file");
                case "Sum":return T("Суммирование исходных каналов","Summing original channels");
                case "Forward":return T("Траектория K-40","K-40 trajectory");
                case "Reverse":return T("Обратный проход","Backward pass");
                case "Search":return T("Поиск эпизода","Episode search");
                case "Control":return T("Проверка по независимым линиям","Checking control lines");
                case "Fit":return T("Оценка разрешения","Measuring resolution");
                case "Range":return T("Интервал выходит за границы записи.","Invalid range.");
                case "Clock":return T("Нарушен порядок временных меток. Карта недоступна.","Invalid recording times.");
                case "Memory":return T("Недостаточно памяти для этой записи.","Recording too large.");
                case "Peaks":return T("Нет однозначных пиков 1461, 1764 и 2615 кэВ","No unique set of three peaks");
                case "Short":return T("Слишком короткая запись","Too short");
                case "g(t)":return T("Оцениваем дрейф","Estimating drift");
                case "ASWF":return T("Сохраняем спектрограмму","Saving spectrogram");
                case "Anchor":return T("Недостаточно стабильных данных для сравнения","Insufficient stable reference data");
                case "Numeric":return T("Расчёт неустойчив. Исходная шкала сохранена.","Unstable calculation.");
                case "Incomplete":return T("Запись не завершена. Закройте её перед анализом.","Complete the recording before analysis.");
                case "Calibration":return T("Не удалось прочитать энергетическую шкалу.","Invalid energy calibration.");
                case "Active":return T("Архив занят. Завершите запись и повторите чтение.","Recording in use.");
                case "ReadError":return T("Ошибка чтения файла.","Could not read file.");
                case "Context":return T("Слишком длинный контекст. Укажите эталон ближе к выделению.","Context too long. Choose a closer reference.");
                case "Gap":return T("Разрыв записи или недопустимая строка. Выберите непрерывный участок.","Gap or invalid row. Select one continuous section.");
                case "Overlap":return T("Эталон пересекает выделение, разрыв или другой интервал. Проверьте границы.","Reference overlaps selection, gap or another interval.");
                case "Ambiguous":return T("Равнозначные варианты. Шкала не изменена.","Ambiguous shift. Original scale retained.");
                case "NoData":return T("Недостаточно данных для оценки.","Insufficient data for estimation.");
                case "Uncertain":return T("Сдвиг не подтверждён. Шкала сохранена.","Shift unconfirmed. Scale unchanged.");
                case "Flat":return T("Изменение усиления не выявлено.","No change in gain detected.");
                case "Partial":return T("Запись прервана. Временный файл не проверен:","Save interrupted. Unverified temporary file:");
                case "Template":return T("В опорном спектре есть пустые группы в полосе","Empty reference bins in band");
                case "Weak":return T("Недостаточно подтверждения по контрольным линиям.","Control lines do not confirm a shift.");
                case "Edge":return T("Оценка на границе диапазона поиска.","Estimate at search boundary.");
                case "Mismatch":return T("Амплитуды смещения не согласуются.","Shift amplitudes disagree.");
                case "NoK":return T("Недостаточно данных в полосе K-40","Insufficient K-40 band data");
                case "Coverage":return T("Не хватает диапазона калибровки или эталона.","Insufficient calibration or reference coverage.");
                case "AlreadyCorrected":return T("Архив уже обрабатывался. Откройте исходную запись.","Already processed. Open the original archive.");
                case "Changed":return T("Исходная запись изменилась.","Source changed.");
                case "LocalOnly":return T("Выберите файл на локальном диске.","Choose a file on a local drive.");
                case "RowLimit":return T("Допустимо от 1 до 200 000 строк.","Expected 1 to 200,000 rows.");
                case "ChannelLimit":return T("Поддерживается до 32 768 каналов.","Up to 32,768 channels are supported.");
                case "MixedGrid":return T("Для коррекции нужна единая сетка каналов и калибровка.","Correction requires one channel grid and calibration.");
                case "Unsupported":return T("Расчёт доступен для 8192 каналов с энергетической калибровкой. Можно просматривать исходную запись.","Requires 8192 calibrated channels. The original recording can still be viewed.");
                default:return id.StartsWith("Проверяем ")||id.StartsWith("Checking ")||id.StartsWith("Сверяем ")?id:
                    T("Ошибка проверки файла. Код ","File verification error ")+id;
            }
        }
        void SaveSpectrogram(){
            string stem=Path.GetFileNameWithoutExtension(path)+"-corrected";
            string name=stem+".aswf";
            for(int i=2;File.Exists(Path.Combine(Path.GetDirectoryName(path),name));i++)
                name=stem+"-"+i+".aswf";
            using(var dialog=new SaveFileDialog{Filter="ASWF (*.aswf)|*.aswf",DefaultExt="aswf",AddExtension=true,
                InitialDirectory=Path.GetDirectoryName(path),FileName=name,OverwritePrompt=false}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                string warning=T("Только для записей с общим дрейфом усиления. При смене источника или расхождении линий результат может быть неверным. В ASWF не сохраняются коэффициенты и покрытие каждой строки. Сохраните отчёт отдельно. Продолжить?",
                    "Only for recordings with common gain drift. Source changes or inconsistent shifts can invalidate correction. Per-row gains and coverage are not stored in ASWF. Save the report separately. Continue?");
                if(MessageBox.Show(this,warning,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2)==DialogResult.Yes)Work(4,dialog.FileName);
            }
        }
        void Work(int mode,string file=null){
            if(cancel!=null||closing||IsDisposed)return;
            if(mode==2&&(d==null||d.P==null||d.Channels!=8192))return;
            if(mode==4&&(!saveLayer.Enabled||result?.G==null))return;
            int key=++generation;var cts=cancel=new CancellationTokenSource();var token=cts.Token;
            int l=selection.Checked?(int)first:0,r=selection.Checked?(int)last+1:(int)count;
            var record=d;var all=sample;var previous=survey;
            committing=confirmStop=false;exporting=mode==4;
            if(exporting)layerState.Text=T("Сохраняем ASWF. Не закрывайте БМ до завершения.","Saving ASWF. Keep BM open until complete.");
            EnableButtons();progress.Value=0;
            message.Text=mode==0?T("Читаем спектрограмму…","Loading…"):
                mode==4?T("Проверяем исходный файл…","Verifying source…"):T("Строим опорный спектр…","Building reference spectrum…");
            Action<string,int> notify=(stage,percent)=>{
                if(stage=="Commit"){
                    Invoke((Action)(()=>{
                        if(cancel==cts&&!token.IsCancellationRequested){
                            committing=true;abort.Enabled=false;message.Text="";
                            layerState.Text=T("Завершаем сохранение…","Finishing save…");
                        }
                    }));
                    return;
                }
                if(!token.IsCancellationRequested)BeginInvoke((Action)(()=>{
                    if(!IsDisposed&&key==generation&&cancel==cts&&!committing){
                        message.Text=(mode==4&&stage=="VerifyCopy"?T("Проверяем новый ASWF","Checking new ASWF"):Explain(stage))+"   "+percent+"%";progress.Value=Math.Max(0,Math.Min(100,percent));
                    }
                }));
            };
            void Finish(Task<object> task){
                try{
                    var value=task.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    if(key!=generation||(mode!=4&&!current()))throw new DriftArchiveException("Changed");
                    if(mode==0){
                        sample=(DriftRead.Sample)value;d=sample.D;Init();
                    }else if(mode==4){
                        layerState.Text=T("Спектрограмма сохранена","Spectrogram saved");
                        message.Text=file;progress.Value=100;
                    }else{
                        survey=(DriftSurvey)value;result=survey.Path;
                        scopePending=false;view.Reset();average.Checked=false;
                        Render();
                    }
                }catch(OperationCanceledException){
                    if(mode==4)layerState.Text=T("Запись остановлена.","Save cancelled.");
                    message.Text=survey==null?T("Остановлено. Данные не изменены.","Cancelled. Data unchanged."):
                        T("Отменено. На экране предыдущий результат.","Cancelled. Previous result retained.");
                }catch(Exception ex){
                    if(mode==4)layerState.Text=T("Не удалось сохранить ASWF","ASWF not saved");
                    var err=ex as DriftArchiveException;
                    if(mode==4&&err?.Code=="Partial"&&token.IsCancellationRequested)
                        layerState.Text=T("Запись остановлена. Временная копия не проверена.","Save cancelled. Temporary copy not verified.");
                    string why=err==null?ex.Message:Explain(err.Code);
                    if(err?.Code=="Template"||err?.Code=="Coverage"&&err.Message!=err.Code)
                        why+=" "+err.Message+T(" кэВ"," keV");
                    if(err?.TemporaryPath!=null)why+=" "+err.TemporaryPath;
                    message.Text=why+
                      (survey!=null?T(" На экране предыдущий результат."," Previous result retained."):"");
                    if(err?.Code=="Changed"){
                        closing=true;MessageBox.Show(this,why,Text);
                    }
                }finally{
                    if(mode==0&&!watcher.Enabled){held?.Dispose();held=null;d=null;sample=null;}
                    committing=confirmStop=exporting=false;cancel=null;cts.Dispose();EnableButtons();if(closing)Close();
                }
            }
            try{
                if(!current())throw new DriftArchiveException("Changed");
                if(mode==0)held=DriftRead.Acquire(path);
                var job=Task.Run<object>(()=>{
                    if(mode==0){
                        var data=DriftRead.Inspect(path,held,ValidateSnapshot,notify,token);
                        return DriftSurvey.Source(data,token);
                    }
                    DriftRead.Check(held,record,ValidateSnapshot,token);
                    if(mode==4){ DriftRead.Export(path,file,record,previous.Path.G,token,notify);return file; }
                    var fresh=new DriftSurvey(all);
                    fresh.Run(l,r,token,notify);
                    notify(T("Сверяем исходные данные","Checking source"),99);
                    DriftRead.Check(held,record,ValidateSnapshot,token);
                    return fresh;
                },token);
                job.ContinueWith(t=>BeginInvoke((Action)(()=>Finish(t))),TaskScheduler.Default);
            }catch(Exception ex){Finish(Task.FromException<object>(ex));}
        }
        internal static string ModelReport(DriftSurvey a){
            var text=new StringBuilder();
            text.AppendLine(a.Broad?T("Модель по пяти полосам","Five-band model"):T("Модель по двум полосам","Two-band model"));
            if(!a.Broad)text.AppendLine(T("Дополнительные полосы недоступны. ","Additional bands unavailable. ")+a.Fallback);
            text.AppendLine(T("Строк с противоречием внутри рабочих полос: ","Rows with conflicting band estimates: ")+a.Disagreements);
            text.AppendLine(T("Контрольных пиков вне полос: ","Out-of-band control peaks: ")+a.ControlCount+
                T(", строк с противоречием: ",", conflicting rows: ")+a.Conflicts);
            text.AppendLine(T("Пиков с отсчётами для сравнения: ","Peaks compared: ")+a.UsedControls+
                T(", сравнений в окнах: ",", window comparisons: ")+a.Comparisons);
            text.AppendLine(T("Строк с поддержкой полос, но без внеполосной проверки: ","Band-supported rows without external peak comparison: ")+a.UncheckedRows);
            text.AppendLine(T("Границы групп, кэВ: ","Bin edges, keV: ")+string.Join(", ",a.Edges.Select(e=>e[0].ToString("F2")+"–"+e[1].ToString("F2"))));
            return text.ToString().TrimEnd();
        }
        internal static string ResultLine(DriftSurvey.Window w){
            string result=w.Modified>0?T("Применена поправка","Adjusted"):Explain(w.Reason??"Flat");
            return result+T(" Оценено: "," Estimated: ")+w.Estimated+"/"+(w.R-w.L)+T(", у границы поиска: ",", at search limit: ")+w.Limited+
                T(", изменено: ",", adjusted: ")+w.Modified+
                (w.Modified>0?T(", дрейф усиления относительно опоры (экстремум): ",", peak gain drift relative to reference: ")+w.Shift.ToString("F2")+" %":"");
        }
        void Render(){
            var a=survey;bool ready=a.Modified>0;
            UpdateScope();
            view.Bind(sample,result);
            plot.Path=result;delta.Checked=false;Display();
            state.Text=ready?(a.Broad?T("Коррекция по пяти полосам","Five-band correction"):T("Коррекция по двум полосам","Two-band correction")):
                a.Tested==0?T("Недостаточно данных","Insufficient data"):T("Дрейф не подтверждён","Drift unconfirmed");

            state.ForeColor=SystemColors.ControlText;
            string scope=a.L==0&&a.R==d.Count?T("Вся запись","Entire recording"):Span(a.L,a.R);
            summary.Text=T("Проверено: ","Checked: ")+a.Tested.ToString("N0")+" / "+(a.R-a.L).ToString("N0")+Environment.NewLine+T("С поправкой: ","Adjusted: ")+a.Modified.ToString("N0")+T(" строк"," rows")+
                Environment.NewLine+T("Исходная шкала: ","Unchanged: ")+(a.R-a.L-a.Modified).ToString("N0")+
                Environment.NewLine+T("На границе поиска, без поправки: ","At search limit, unchanged: ")+a.Limited+
                (a.R-a.L==d.Count?"":Environment.NewLine+T("Вне выделения: ","Outside selection: ")+(d.Count-a.R+a.L)+
                    Environment.NewLine+T("В экспорт входят все строки.","All rows are exported."));
            message.Text=ready&&result.G.Any(g=>g<1)?T("Выше ","Above ")+d.Energy(7167.5).ToString("F1")+
                T(" кэВ расширение шкалы ограничено."," keV, scale expansion is limited."):ready?"":T("Поправка не рассчитана. См. отчёт.","No correction. See report.");
            layerState.Text=ready?T("Спектрограмма не сохранена","Unsaved preview"):"";
            var text=new StringBuilder();
            text.AppendLine(Text).AppendLine("SHA-256 "+BitConverter.ToString(d.Digest).Replace("-","")).AppendLine(scope).AppendLine(summary.Text);
            text.AppendLine(T("Проверено строк: ","Rows evaluated: ")+a.Tested+" / "+(a.R-a.L));
            text.AppendLine(ModelReport(a));
            text.AppendLine(T("Общее усиление относительно начала записи. Бежевая метка слева означает неполное время наблюдения. Требуется поддержка сдвига в двух полосах и проверка неопределённости. Слабые или неразрешённые контрольные пики могут не выявить противоречие. Разрешение отдельно не проверяется.",
                "Common gain relative to the start. A tan left margin marks time gaps. Two supporting bands and an uncertainty check are required. Weak or unresolved control peaks may miss conflicts. Resolution is not tested."));
            text.AppendLine(T("Последний канал оставлен без изменения. Возможны импульсы переполнения.","Last channel retained unchanged. It may contain overflow counts."));
            text.AppendLine(T("При расширении полная коррекция действует до входной энергии ","For expansion, full correction applies up to input energy ")+
                d.Energy(7167.5).ToString("F1")+T(" кэВ."," keV."));
            text.AppendLine(T("Опора, нумерация с нуля, правая граница исключена: ","Reference, zero-based, end excluded: ")+
                "[0, "+a.ReferenceStop+")"+T(", использовано строк: ",", rows used: ")+a.ReferenceCount);
            text.AppendLine(T("Исключённые индексы: ","Excluded indices: ")+
                string.Join(", ",Enumerable.Range(0,a.ReferenceStop).Where(i=>!d.Valid[i])));
            text.AppendLine(T("Интервалы по убыванию модуля дрейфа: ","Intervals by absolute gain drift: ")+a.Windows.Count);
            foreach(var w in a.Windows)text.AppendLine("["+w.L+", "+w.R+")  "+Span(w.L,w.R)+"  "+ResultLine(w));
            if(ready){
                text.AppendLine(T("Строка с нуля, усиление, правая граница покрытия в координатах границ каналов. Канал 8191 сохранён отдельно.",
                    "Zero-based row, gain, exclusive coverage end in channel-edge coordinates. Bin 8191 retained separately."));
                text.AppendLine("row\tgain\tend");
                for(int i=0;i<result.G.Length;i++){
                    double gain=result.G[i];
                    text.Append(i).Append('\t').Append(gain.ToString("R",CultureInfo.InvariantCulture)).Append('\t')
                        .AppendLine(Math.Min(8191,DriftView.EndEdge(gain)).ToString("R",CultureInfo.InvariantCulture));
                }
            }
            reportText=text.ToString();
            tabs.SelectedIndex=0;
            compare.Controls[1].Visible=ready;
            compare.ColumnStyles[1].Width=ready?50:0;
            tabs.TabPages[0].Text=ready?T("Сравнение","Compare"):T("Исходная","Original");
            plot.Zoom(0,double.MaxValue);
        }
        async void Save(){
            if(cancel!=null||sample==null||!current())return;
            int key=generation;
            using(var dialog=new SaveFileDialog{Filter="Text (*.txt)|*.txt",FileName="BM-preview-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt",OverwritePrompt=false}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                if(IsDisposed||key!=generation||!current()||cancel!=null)return;
                var cts=cancel=new CancellationTokenSource();
                var token=cts.Token;
                EnableButtons();
                string temp=null;
                try{
                    var file=Path.GetFullPath(dialog.FileName);
                    if(!file.EndsWith(".txt",StringComparison.OrdinalIgnoreCase)||File.Exists(file)||file.StartsWith(@"\\")||file.IndexOf(':',2)>=0)
                        throw new IOException(T("Укажите новое имя локального отчёта .txt.","Choose a new local .txt name."));
                    var dir=new DirectoryInfo(Path.GetDirectoryName(file));
                    if(new DriveInfo(dir.Root.FullName).DriveType!=DriveType.Fixed)throw new IOException("Local disk only");
                    for(var part=dir;part!=null;part=part.Parent)if((part.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Reparse point");
                    string candidate=Path.Combine(dir.FullName,".bm-preview-"+Guid.NewGuid().ToString("N")+".tmp");
                    byte[] bytes=new UTF8Encoding(false).GetBytes(reportText);
                    message.Text=T("Проверка архива…","Checking archive…");
                    await Task.Run(()=>DriftRead.Check(held,d,ValidateSnapshot,token),token);
                    token.ThrowIfCancellationRequested();
                    if(key!=generation||!current())throw new DriftArchiveException("Changed");
                    using(var fs=new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        temp=candidate;fs.Write(bytes,0,bytes.Length);fs.Flush(true);
                    }

                    if(key!=generation||!current()||!File.ReadAllBytes(temp).SequenceEqual(bytes))throw new IOException(Explain("Changed"));
                    File.Move(temp,file);temp=null;message.Text=T("Отчёт сохранён. ","Report saved. ")+file;
                }catch(OperationCanceledException){message.Text=T("Отменено.","Cancelled.");}
                catch(Exception ex){message.Text=T("Отчёт не сохранён. ","Report not saved. ")+ex.Message;MessageBox.Show(this,message.Text+(temp==null?"":"\r\n"+temp),Text);}
                finally{cancel=null;cts.Dispose();EnableButtons();if(closing)Close();}
            }
        }
    }
}
