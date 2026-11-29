using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Faemyr;
public partial class MainWindow
{
 EqualizerPreferences equalizerPreferences=new();
 string EqualizerSettingsPath=>System.IO.Path.Combine(Paths.Data,"equalizer.json");
 void LoadEqualizer(){equalizerPreferences=EqualizerPreferences.Load(EqualizerSettingsPath);audio.Equalizer.Profile=equalizerPreferences.Profile();}
 // Applies a profile to the running stream and refreshes the signal path.
 void ApplyEqualizerLive(EqualizerProfile profile)
 {
  try{if(audio.ApplyEqualizer(profile))SyncPlaybackVisuals();}
  catch(Exception ex)when(ex is InvalidOperationException or IOException or System.Runtime.InteropServices.COMException){Status.Text=L.T("Ekolayzır uygulanamadı: ")+ex.Message;}
  if(now!=null&&(audio.IsPlaying||audio.IsPaused))SetSignal(audio.Signal+(now.WavPackMode.Length>0?"\nWavPack: "+now.WavPackMode:""));
 }
 static string EqualizerNumber(double value)=>value.ToString("0.##",CultureInfo.CurrentCulture);
 static bool TryEqualizerNumber(string text,out double value)=>double.TryParse(text.Trim(),NumberStyles.Float,CultureInfo.CurrentCulture,out value)&&double.IsFinite(value)||double.TryParse(text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&double.IsFinite(value);
 static string[] EqualizerTypeNames=>[L.T("Tepe"),L.T("Alçak raf"),L.T("Yüksek raf"),L.T("Alçak geçiren"),L.T("Yüksek geçiren")];
 sealed record EqualizerRow(Grid View,CheckBox On,ComboBox Type,TextBox Frequency,TextBox Gain,TextBox Q);
 SettingsSection BuildEqualizerSettings(Window owner)
 {
  var draft=equalizerPreferences.Copy();var stack=new StackPanel();var scroll=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  TextBlock Text(string text,bool heading=false){var label=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=heading?19:12,FontWeight=heading?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,heading?18:6,0,8)};label.SetResourceReference(TextBlock.ForegroundProperty,heading?"Ink":"Muted");stack.Children.Add(label);return label;}
  Button Action(string text,Panel host){var button=new Button{Content=text,Margin=new Thickness(0,0,8,8),Padding=new Thickness(14,8,14,8)};host.Children.Add(button);return button;}
  bool loading=false;var apply=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
  Text(L.T("Parametrik ekolayzır"),true);
  var enabled=new CheckBox{Content=L.T("Ekolayzırı etkinleştir"),IsChecked=draft.Enabled,Margin=new Thickness(0,6,0,8)};enabled.SetResourceReference(Control.ForegroundProperty,"Ink");stack.Children.Add(enabled);
  Text(L.T("Ekolayzır ses örneklerini değiştirir; açıkken çıkış bit-perfect değildir. Kapalıyken ya da tüm bantlar düzken ses hiç işlenmez. Kırpılmayı önlemek için ön kazanç gerektiği kadar otomatik düşürülür; sıkıştırma veya limiter uygulanmaz. DSD/DoP çıkışında uygulanmaz."));
  Text(L.T("Değişiklikler çalarken hemen duyulur. Ekolayzırı açıp kapatmak çalmayı kaldığı yerden yeniden başlatır. Vazgeç önceki ayara döner."));
  Text(L.T("Ön ayar"),true);
  var presetRow=new WrapPanel();stack.Children.Add(presetRow);
  var presets=new ComboBox{MinWidth=220,Margin=new Thickness(0,0,8,8)};System.Windows.Automation.AutomationProperties.SetName(presets,L.T("Ön ayar"));presetRow.Children.Add(presets);
  var import=Action(L.T("AutoEQ / Equalizer APO dosyası içe aktar…"),presetRow);var delete=Action(L.T("Ön ayarı sil"),presetRow);
  var saveRow=new WrapPanel();stack.Children.Add(saveRow);
  var presetName=new TextBox{MinWidth=220,Margin=new Thickness(0,0,8,8),ToolTip=L.T("Ön ayar adı")};System.Windows.Automation.AutomationProperties.SetName(presetName,L.T("Ön ayar adı"));saveRow.Children.Add(presetName);var savePreset=Action(L.T("Ön ayarı kaydet"),saveRow);
  Text(L.T("Ön kazanç (dB) · −30 ile 0"));
  var preamp=new TextBox{Text=EqualizerNumber(draft.PreampDb),MaxWidth=160,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,8)};System.Windows.Automation.AutomationProperties.SetName(preamp,L.T("Ön kazanç (dB)"));stack.Children.Add(preamp);
  Text(L.T("Tepki eğrisi · 48 kHz"),true);
  var curve=new System.Windows.Shapes.Path{StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round};curve.SetResourceReference(Shape.StrokeProperty,"Accent");
  var axis=new Line{StrokeThickness=1,StrokeDashArray=[4,4]};axis.SetResourceReference(Shape.StrokeProperty,"Line");
  var canvas=new Canvas{Height=150,ClipToBounds=true,Children={axis,curve}};
  var curveBox=new Border{Child=canvas,Padding=new Thickness(10),Margin=new Thickness(0,0,0,6)};curveBox.SetResourceReference(Border.BackgroundProperty,"ControlSurface");curveBox.SetResourceReference(Border.CornerRadiusProperty,"UiCardRadius");stack.Children.Add(curveBox);
  var summary=Text("");
  Text(L.T("Bantlar"),true);
  var header=new Grid{Margin=new Thickness(0,0,0,4)};var rows=new StackPanel();stack.Children.Add(header);stack.Children.Add(rows);
  void Columns(Grid grid){foreach(var width in new[]{36.0,150,110,100,80,40})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width)});}
  Columns(header);string[] titles=["",L.T("Tür"),L.T("Frekans (Hz)"),L.T("Kazanç (dB)"),"Q",""];for(int i=0;i<titles.Length;i++){var t=new TextBlock{Text=titles[i],FontSize=12};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumn(t,i);header.Children.Add(t);}
  var actions=new WrapPanel{Margin=new Thickness(0,6,0,0)};stack.Children.Add(actions);var add=Action(L.T("Bant ekle"),actions);var reset=Action(L.T("Düzle"),actions);
  var validation=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};validation.SetResourceReference(TextBlock.ForegroundProperty,"Accent");stack.Children.Add(validation);
  var bandRows=new List<EqualizerRow>();
  void Changed(){if(loading)return;apply.Stop();apply.Start();}
  void AddRow(EqualizerBand band)
  {
   var grid=new Grid{Margin=new Thickness(0,0,0,6)};Columns(grid);
   var on=new CheckBox{IsChecked=band.Enabled,VerticalAlignment=VerticalAlignment.Center,ToolTip=L.T("Bandı etkinleştir")};
   var type=new ComboBox{ItemsSource=EqualizerTypeNames,SelectedIndex=(int)band.Type,Margin=new Thickness(0,0,8,0)};
   TextBox Field(double value,string name){var box=new TextBox{Text=EqualizerNumber(value),Margin=new Thickness(0,0,8,0)};System.Windows.Automation.AutomationProperties.SetName(box,name);box.TextChanged+=(_,_)=>Changed();return box;}
   var frequency=Field(band.Frequency,L.T("Frekans (Hz)"));var gain=Field(band.GainDb,L.T("Kazanç (dB)"));var q=Field(band.Q,"Q");
   var remove=new Button{Content="×",Padding=new Thickness(0),Margin=new Thickness(0),ToolTip=L.T("Bandı sil")};System.Windows.Automation.AutomationProperties.SetName(remove,L.T("Bandı sil"));
   int column=0;foreach(UIElement element in new UIElement[]{on,type,frequency,gain,q,remove}){Grid.SetColumn(element,column++);grid.Children.Add(element);}
   var row=new EqualizerRow(grid,on,type,frequency,gain,q);bandRows.Add(row);rows.Children.Add(grid);
   on.Checked+=(_,_)=>Changed();on.Unchecked+=(_,_)=>Changed();type.SelectionChanged+=(_,_)=>Changed();
   remove.Click+=(_,_)=>{bandRows.Remove(row);rows.Children.Remove(grid);add.IsEnabled=bandRows.Count<EqualizerPreferences.MaxBands;Changed();};
  }
  void LoadBands()
  {
   loading=true;try{rows.Children.Clear();bandRows.Clear();foreach(var band in draft.Bands)AddRow(band);preamp.Text=EqualizerNumber(draft.PreampDb);enabled.IsChecked=draft.Enabled;add.IsEnabled=bandRows.Count<EqualizerPreferences.MaxBands;}finally{loading=false;}
  }
  void LoadPresets()
  {
   loading=true;try{var names=new List<string>{L.T("Düz")};names.AddRange(draft.Presets.Select(p=>p.Name));presets.ItemsSource=names;presets.SelectedItem=draft.PresetName.Length>0&&names.Contains(draft.PresetName)?draft.PresetName:null;delete.IsEnabled=presets.SelectedIndex>0;}finally{loading=false;}
  }
  // Reads every field. On success the draft holds exactly what is shown.
  bool Read(out string error)
  {
   error="";var bands=new List<EqualizerBand>();
   if(!TryEqualizerNumber(preamp.Text,out double pre)||pre is < EqualizerPreferences.MinPreamp or > 0){error=L.T("Ön kazancı −30 ile 0 dB arasında gir.");return false;}
   for(int i=0;i<bandRows.Count;i++)
   {
    var r=bandRows[i];
    if(!TryEqualizerNumber(r.Frequency.Text,out double f)||!TryEqualizerNumber(r.Gain.Text,out double g)||!TryEqualizerNumber(r.Q.Text,out double q)||r.Type.SelectedIndex<0){error=L.T($"Bant {i+1}: frekans, kazanç ve Q için sayı gir.");return false;}
    var band=new EqualizerBand((EqualizerBandType)r.Type.SelectedIndex,f,g,q,r.On.IsChecked==true);
    if(!band.Valid){error=L.T($"Bant {i+1}: frekans 10–40000 Hz, kazanç −24 ile +24 dB, Q 0,1 ile 20 arasında olmalı.");return false;}
    bands.Add(band);
   }
   draft.Enabled=enabled.IsChecked==true;draft.PreampDb=pre;draft.Bands=bands;return true;
  }
  void DrawCurve()
  {
   var design=EqualizerDesign.Create(new(true,draft.PreampDb,draft.Bands.ToArray()),48000);
   double width=Math.Max(1,canvas.ActualWidth),height=canvas.Height;
   var points=Enumerable.Range(0,240).Select(i=>20*Math.Pow(1000,i/239.0)).Select(f=>design.ResponseDb(f)).ToArray();
   double range=Math.Max(12,Math.Ceiling(points.Max(Math.Abs)/6)*6);double Y(double db)=>height/2-db/range*(height/2-4);
   var geometry=new StreamGeometry();using(var context=geometry.Open()){context.BeginFigure(new Point(0,Y(points[0])),false,false);for(int i=1;i<points.Length;i++)context.LineTo(new Point(i*width/(points.Length-1),Y(points[i])),true,false);}geometry.Freeze();curve.Data=geometry;
   axis.X1=0;axis.X2=width;axis.Y1=axis.Y2=Y(0);
   summary.Text=L.T($"Etkin ön kazanç {design.EffectivePreampDb:+0.0;-0.0;0.0} dB · en yüksek yükseltme {design.PeakBoostDb:0.0} dB · {design.Filters.Length} etkin bant · aralık ±{range:0} dB");
  }
  void Update(){if(Read(out string error)){validation.Text="";DrawCurve();ApplyEqualizerLive(draft.Profile());}else validation.Text=error;}
  apply.Tick+=(_,_)=>{apply.Stop();Update();};
  canvas.SizeChanged+=(_,_)=>DrawCurve();
  enabled.Checked+=(_,_)=>Changed();enabled.Unchecked+=(_,_)=>Changed();preamp.TextChanged+=(_,_)=>Changed();
  add.Click+=(_,_)=>{if(bandRows.Count>=EqualizerPreferences.MaxBands)return;AddRow(new EqualizerBand(EqualizerBandType.Peak,1000,0,1));add.IsEnabled=bandRows.Count<EqualizerPreferences.MaxBands;Changed();};
  reset.Click+=(_,_)=>{draft.Bands=[];draft.PreampDb=0;draft.PresetName="";LoadBands();LoadPresets();Changed();};
  presets.SelectionChanged+=(_,_)=>
  {
   if(loading||presets.SelectedIndex<0)return;delete.IsEnabled=presets.SelectedIndex>0;
   if(presets.SelectedIndex==0){draft.Bands=[];draft.PreampDb=0;draft.PresetName="";}
   else{var preset=draft.Presets[presets.SelectedIndex-1];draft.Bands=preset.Bands.ToList();draft.PreampDb=preset.PreampDb;draft.PresetName=preset.Name;presetName.Text=preset.Name;}
   LoadBands();Changed();
  };
  void StorePreset(EqualizerPreset preset){draft.Presets.RemoveAll(p=>p.Name.Equals(preset.Name,StringComparison.OrdinalIgnoreCase));draft.Presets.Add(preset);draft.PresetName=preset.Name;LoadPresets();}
  savePreset.Click+=(_,_)=>
  {
   string name=presetName.Text.Trim();if(name.Length==0){validation.Text=L.T("Ön ayar için bir ad gir.");return;}
   if(!Read(out string error)){validation.Text=error;return;}
   StorePreset(new EqualizerPreset{Name=name,PreampDb=draft.PreampDb,Bands=draft.Bands.ToList()});validation.Text=L.T("Ön ayar kaydedildi. Kalıcı olması için Kaydet'e bas.");
  };
  delete.Click+=(_,_)=>{if(presets.SelectedIndex<=0)return;draft.Presets.RemoveAt(presets.SelectedIndex-1);draft.PresetName="";LoadPresets();};
  import.Click+=(_,_)=>
  {
   var picker=new OpenFileDialog{Title=L.T("AutoEQ / Equalizer APO dosyası içe aktar…"),Filter=L.T("Parametrik EQ dosyası|*.txt|Tüm dosyalar|*.*")};if(picker.ShowDialog(owner)!=true)return;
   try
   {
    var info=new FileInfo(picker.FileName);if(info.Length>1024*1024)throw new InvalidDataException(L.T("Dosya bir parametrik EQ profili için fazla büyük."));
    string name=System.IO.Path.GetFileNameWithoutExtension(picker.FileName).Replace("ParametricEQ","",StringComparison.OrdinalIgnoreCase).Trim(' ','-','_');if(name.Length==0)name=L.T("İçe aktarılan profil");
    var result=ParametricEqualizerFile.Parse(File.ReadAllText(picker.FileName),name);
    if(result.Preset.Bands.Count==0){validation.Text=L.T("Dosyada kullanılabilir filtre bulunamadı.")+(result.Warnings.Count>0?"\n"+string.Join("\n",result.Warnings):"");return;}
    draft.Bands=result.Preset.Bands.ToList();draft.PreampDb=result.Preset.PreampDb;draft.Enabled=true;StorePreset(result.Preset);presetName.Text=result.Preset.Name;LoadBands();Update();
    validation.Text=L.T($"İçe aktarıldı: {result.Preset.Name} · {result.Preset.Bands.Count} bant.")+(result.Warnings.Count>0?"\n"+string.Join("\n",result.Warnings):"");
   }
   catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException){validation.Text=L.T("Dosya okunamadı: ")+ex.Message;}
  };
  LoadBands();LoadPresets();presetName.Text=draft.PresetName;
  foreach(var control in new Control[]{enabled})control.SetResourceReference(Control.ForegroundProperty,"Ink");
  bool Valid(){apply.Stop();bool ok=Read(out string error);validation.Text=ok?"":error;return ok;}
  void Save(){if(!Valid())return;draft.Save(EqualizerSettingsPath);equalizerPreferences=draft.Copy();ApplyEqualizerLive(equalizerPreferences.Profile());}
  void Cancel(){apply.Stop();ApplyEqualizerLive(equalizerPreferences.Profile());}
  return new(scroll,Save,Cancel,Valid);
 }
}
