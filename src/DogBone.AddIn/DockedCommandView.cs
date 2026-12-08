using System.Globalization;
using System.IO;
using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;
using Imaging=System.Windows.Media.Imaging;
using Input=System.Windows.Input;
using Automation=System.Windows.Automation.AutomationProperties;
using Drawing=System.Drawing;

namespace DogBone.AddIn;

// This view uses one WPF presentation surface. The WinForms command controls supply the
// same values, events and selection state as the standalone dialog, without creating HWNDs.
internal sealed class DockedCommandView : IDisposable {
    readonly Action<Control> activate;
    readonly ToolTip hints;
    readonly List<Action> sync=[];
    readonly Dictionary<int,M.SolidColorBrush> palette=[];
    bool updating,disposed;
    internal C.Grid Root {get;}=new();
    internal bool IsEditingNumber=>Input.Keyboard.FocusedElement is C.TextBox edit&&Root.IsAncestorOf(edit);

    internal DockedCommandView(IEnumerable<(string Title,ParameterGrid Grid,bool Expanded)> sections,
        Button[] footer,CommandSymbol symbol,Func<string> title,Func<string> notice,ToolTip hints,Action<Control> activate,Func<Keys,bool,bool> shortcut) {
        this.activate=activate;this.hints=hints;
        Root.Resources.MergedDictionaries.Add(new W.ResourceDictionary{Source=new Uri("/DogBone.AddIn;component/DockedStyles.xaml",UriKind.Relative)});
        Root.Focusable=true;Root.UseLayoutRounding=true;Root.SnapsToDevicePixels=true;Root.Background=Brush(Drawing.Color.FromArgb(245,245,245));
        M.TextOptions.SetTextFormattingMode(Root,M.TextFormattingMode.Display);
        Root.SetValue(C.Control.FontFamilyProperty,new M.FontFamily("Microsoft YaHei UI"));
        Root.SetValue(C.Control.FontSizeProperty,12d);
        Root.SetValue(C.Control.ForegroundProperty,Brush(Drawing.Color.FromArgb(65,65,65)));
        Root.RowDefinitions.Add(new C.RowDefinition{Height=new W.GridLength(1,W.GridUnitType.Star)});
        Root.RowDefinitions.Add(new C.RowDefinition{Height=new W.GridLength(40)});
        var scroll=new C.ScrollViewer{VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled};
        var page=new C.StackPanel();scroll.Content=page;Root.Children.Add(scroll);
        var breadcrumb=new C.StackPanel{Orientation=C.Orientation.Horizontal,Margin=new W.Thickness(12,4,8,4)};
        breadcrumb.Children.Add(new C.Image{Source=Icon(CommandArt.Icon(symbol,32)),Width=20,Height=20,Margin=new W.Thickness(0,0,7,0)});
        var heading=new C.TextBlock{VerticalAlignment=W.VerticalAlignment.Center,Foreground=Brush(Drawing.Color.FromArgb(0,157,209))};
        breadcrumb.Children.Add(heading);
        var message=new C.TextBlock{Margin=new W.Thickness(12,3,8,4),TextWrapping=W.TextWrapping.Wrap};
        page.Children.Add(breadcrumb);page.Children.Add(message);
        sync.Add(()=>{heading.Text=title();message.Text=notice();message.Visibility=Visibility(message.Text.Length>0);});
        foreach(var section in sections) {
            var expander=new C.Expander{Header=section.Title,IsExpanded=section.Expanded,Style=(W.Style)Root.FindResource("Section")};
            expander.Content=Fields(section.Grid);page.Children.Add(expander);
        }
        var bar=new C.Grid{Margin=new W.Thickness(10,5,10,5)};
        for(int i=0;i<footer.Length;i++) {
            var button=footer[i];bar.ColumnDefinitions.Add(new C.ColumnDefinition{Width=button.Name=="ApplyNext"?new W.GridLength(36):new W.GridLength(1,W.GridUnitType.Star)});
            var view=Widget(button);view.Margin=new W.Thickness(3,1,3,1);C.Grid.SetColumn(view,i);bar.Children.Add(view);
        }
        C.Grid.SetRow(bar,1);Root.Children.Add(bar);
        Root.PreviewKeyDown+=(_,e)=>{
            if(Input.Keyboard.FocusedElement is C.TextBox)return;
            if(e.Key==Input.Key.Enter||e.Key==Input.Key.Tab)
                e.Handled=shortcut(e.Key==Input.Key.Enter?Keys.Enter:Keys.Tab,e.IsRepeat);
        };
        Refresh();
    }

    static W.Visibility Visibility(bool shown)=>shown?W.Visibility.Visible:W.Visibility.Collapsed;
    M.SolidColorBrush Brush(Drawing.Color color){
        int key=color.ToArgb();
        if(palette.TryGetValue(key,out var brush))return brush;
        brush=new M.SolidColorBrush(M.Color.FromArgb(color.A,color.R,color.G,color.B));brush.Freeze();palette.Add(key,brush);return brush;
    }
    static Imaging.BitmapImage Icon(Drawing.Image image) {
        using var stream=new MemoryStream();image.Save(stream,Drawing.Imaging.ImageFormat.Png);stream.Position=0;
        var bitmap=new Imaging.BitmapImage();bitmap.BeginInit();bitmap.CacheOption=Imaging.BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();return bitmap;
    }

    C.Grid Fields(ParameterGrid fields) {
        var grid=new C.Grid{Margin=new W.Thickness(12,3,12,4)};
        grid.ColumnDefinitions.Add(new C.ColumnDefinition{Width=new W.GridLength(fields.ColumnStyles[0].Width)});
        grid.ColumnDefinitions.Add(new C.ColumnDefinition{Width=new W.GridLength(1,W.GridUnitType.Star)});
        foreach(Control editor in fields.Controls.Cast<Control>().OrderBy(c=>fields.GetRow(c))) {
            var field=fields.Fields.FirstOrDefault(f=>f.Editor==editor);
            int row=grid.RowDefinitions.Count;grid.RowDefinitions.Add(new C.RowDefinition{Height=W.GridLength.Auto});
            var widget=Widget(editor);W.FrameworkElement content=widget;
            if(field.Editor==null)C.Grid.SetColumnSpan(content,2);
            else {
                if(field.Unit!=null) {
                    var unit=new C.DockPanel();var text=new C.TextBlock{Text=field.Unit,Width=fields.ColumnStyles[2].Width-4,VerticalAlignment=W.VerticalAlignment.Center,Margin=new W.Thickness(4,0,0,0),Foreground=M.Brushes.DimGray};
                    C.DockPanel.SetDock(text,C.Dock.Right);unit.Children.Add(text);unit.Children.Add(widget);content=unit;
                }
                var label=new C.TextBlock{Text=field.Caption,VerticalAlignment=W.VerticalAlignment.Center,Margin=new W.Thickness(0,1,5,1)};
                C.Grid.SetRow(label,row);grid.Children.Add(label);C.Grid.SetColumn(content,1);
                if(string.IsNullOrEmpty(Automation.GetName(widget)))Automation.SetName(widget,field.Caption);
            }
            C.Grid.SetRow(content,row);grid.Children.Add(content);
        }
        return grid;
    }

    W.FrameworkElement Widget(Control model) {
        W.FrameworkElement element;
        switch(model) {
            case NumericUpDown number: element=Number(number);break;
            case CheckBox check:
                if(check.Appearance==Appearance.Button) {
                    var toggle=new C.Primitives.ToggleButton{Content=check.Text,Template=(C.ControlTemplate)Root.FindResource("FlatButton"),
                        BorderThickness=new W.Thickness(1),BorderBrush=M.Brushes.Silver,Padding=new W.Thickness(5,2,5,2),MinHeight=24,VerticalAlignment=W.VerticalAlignment.Center};
                    toggle.Click+=(_,_)=>{if(!updating){check.Checked=toggle.IsChecked==true;Refresh();}};
                    sync.Add(()=>{toggle.IsChecked=check.Checked;toggle.Background=check.Checked?M.Brushes.LightBlue:Brush(check.BackColor);});
                    element=toggle;break;
                }
                var box=new C.CheckBox{Content=check.Text,Template=(C.ControlTemplate)Root.FindResource("CheckOption"),MinHeight=23};
                box.Click+=(_,_)=>{if(!updating){check.Checked=box.IsChecked==true;Refresh();}};
                sync.Add(()=>box.IsChecked=check.Checked);element=box;break;
            case Button button:
                var action=new C.Button{Template=(C.ControlTemplate)Root.FindResource("FlatButton"),MinHeight=24,BorderThickness=new W.Thickness(1),
                    Padding=new W.Thickness(4,1,4,1),Margin=new W.Thickness(0,1,0,1)};
                if(button.TextAlign==Drawing.ContentAlignment.MiddleLeft){action.HorizontalContentAlignment=W.HorizontalAlignment.Left;action.MinHeight=50;}
                if(button.Name=="EditPreview")action.MinHeight=29;
                if(button.Image!=null){action.Width=32;action.Height=32;action.Padding=new W.Thickness(1);action.Margin=new W.Thickness(0,1,5,1);
                    action.Content=new C.Image{Source=Icon(button.Image),Width=20,Height=20};Automation.SetName(action,hints.GetToolTip(button));}
                else if(button.Name=="DirectionAuto"){action.Width=44;action.Height=32;action.Margin=new W.Thickness(0,1,5,1);}
                action.Click+=(_,_)=>{activate(button);Refresh();};
                sync.Add(()=>{
                    if(button.Image==null){action.Content=button.Text;Automation.SetName(action,button.Text);}
                    action.Background=Brush(button.BackColor);action.Foreground=Brush(button.ForeColor);
                    action.BorderBrush=Brush(button.FlatAppearance.BorderColor.IsEmpty?Drawing.Color.Silver:button.FlatAppearance.BorderColor);
                });element=action;break;
            case LinkLabel link:
                var command=new C.Button{Content=new C.TextBlock{Text=link.Text,TextDecorations=W.TextDecorations.Underline},
                    Template=(C.ControlTemplate)Root.FindResource("FlatButton"),HorizontalAlignment=W.HorizontalAlignment.Left,Background=M.Brushes.Transparent,
                    BorderThickness=new W.Thickness(0),Padding=new W.Thickness(0,1,0,1),Foreground=Brush(link.LinkColor)};
                Automation.SetName(command,link.Text);
                command.Click+=(_,_)=>{activate(link);Refresh();};element=command;break;
            case Label label:
                var paragraph=new C.TextBlock{TextWrapping=W.TextWrapping.Wrap,Margin=new W.Thickness(0,2,0,2),VerticalAlignment=W.VerticalAlignment.Center};
                sync.Add(()=>{paragraph.Text=label.Text;paragraph.Foreground=Brush(label.ForeColor);});element=paragraph;break;
            case ListBox list:
                var items=new C.ListBox{MaxHeight=90};
                sync.Add(()=>{if(!list.Visible)return;var rows=list.Items.Cast<object>().Select(i=>i.ToString()).ToArray();
                    if(!items.Items.Cast<string?>().SequenceEqual(rows))items.ItemsSource=rows;});
                element=items;break;
            case FlowLayoutPanel flow:
                var group=new C.WrapPanel();foreach(Control child in flow.Controls)group.Children.Add(Widget(child));element=group;break;
            case PictureBox picture when picture.Image!=null:
                element=new C.Image{Source=Icon(picture.Image),Width=picture.Width,Height=picture.Height,Margin=new W.Thickness(0,0,5,0)};break;
            default: throw new InvalidOperationException("未知命令面板控件："+model.GetType().Name);
        }
        if(!string.IsNullOrEmpty(model.Name))Automation.SetAutomationId(element,model.Name);
        sync.Add(()=>{element.Visibility=Visibility(model.Visible);element.IsEnabled=model.Enabled;
            var tip=hints.GetToolTip(model);element.ToolTip=string.IsNullOrEmpty(tip)?null:tip;});
        return element;
    }

    W.FrameworkElement Number(NumericUpDown number) {
        var grid=new C.DockPanel{MinHeight=20,VerticalAlignment=W.VerticalAlignment.Top,Margin=new W.Thickness(0,1,0,11)};
        var edit=new C.TextBox{VerticalContentAlignment=W.VerticalAlignment.Center,Padding=new W.Thickness(2,0,2,0),
            BorderBrush=M.Brushes.DarkGray,BorderThickness=new W.Thickness(1)};
        Input.InputMethod.SetIsInputMethodEnabled(edit,false);
        Automation.SetName(edit,number.AccessibleName??"数值");
        Automation.SetAutomationId(edit,number.Name+"Input");
        var arrows=new C.StackPanel{Width=16};C.DockPanel.SetDock(arrows,C.Dock.Right);
        string Formatted()=>number.Value.ToString("F"+number.DecimalPlaces,CultureInfo.CurrentCulture);
        const NumberStyles style=NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingWhite|NumberStyles.AllowTrailingWhite;
        void CommitEdit() {
            if(decimal.TryParse(edit.Text,style,CultureInfo.CurrentCulture,out var parsed))
                number.Value=Math.Clamp(decimal.Round(parsed,number.DecimalPlaces),number.Minimum,number.Maximum);
            edit.Text=Formatted();
        }
        foreach(var step in new[]{number.Increment,-number.Increment}) {
            var button=new C.Primitives.RepeatButton{Template=(C.ControlTemplate)Root.FindResource("SpinnerArrow"),
                Tag=step>0?"Up":"Down",Height=10,Focusable=false,IsTabStop=false};
            Automation.SetName(button,step>0?"增加":"减少");
            button.Click+=(_,_)=>{number.Value=Math.Clamp(number.Value+step,number.Minimum,number.Maximum);edit.Text=Formatted();Refresh();};
            arrows.Children.Add(button);
        }
        edit.TextChanged+=(_,_)=>{
            if(!updating&&decimal.TryParse(edit.Text,style,CultureInfo.CurrentCulture,out var value)&&value>=number.Minimum&&value<=number.Maximum&&
                decimal.Round(value,number.DecimalPlaces)==value)
                number.Value=value;
        };
        edit.PreviewMouseLeftButtonDown+=(_,e)=>{
            bool wasFocused=edit.IsKeyboardFocused;
            DockedNumberInput.Focus(edit);
            if(!wasFocused&&edit.IsKeyboardFocused){edit.SelectAll();e.Handled=true;}
        };
        edit.LostKeyboardFocus+=(_,_)=>CommitEdit();
        edit.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Input.Key.Enter){CommitEdit();edit.SelectAll();e.Handled=true;}
            else if(e.Key is Input.Key.Up or Input.Key.Down){number.Value=Math.Clamp(number.Value+(e.Key==Input.Key.Up?1:-1)*number.Increment,number.Minimum,number.Maximum);edit.Text=Formatted();e.Handled=true;}
        };
        sync.Add(()=>{if(!edit.IsKeyboardFocused&&edit.Text!=Formatted())edit.Text=Formatted();});
        grid.Children.Add(arrows);grid.Children.Add(edit);return grid;
    }
    internal void Refresh() {
        if(disposed||updating)return;
        updating=true;try{foreach(var update in sync)update();}finally{updating=false;}
    }
    public void Dispose(){disposed=true;sync.Clear();}
}
