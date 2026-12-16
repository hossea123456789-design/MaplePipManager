using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;

namespace CropPipViewer;

internal sealed class CropLayoutWindow : Window
{
    private readonly CropItem _crop;
    private readonly BitmapSource? _source;
    private readonly ObservableCollection<CropLayoutPart> _parts;
    private readonly DataGrid _grid;
    private readonly ScrollViewer _previewScroll;
    private readonly Canvas _preview;
    private readonly ScaleTransform _previewScale = new(1,1);
    private readonly Dictionary<CropLayoutPart, Border> _partVisuals = new(ReferenceEqualityComparer.Instance);
    private readonly List<FrameworkElement> _selectionDecorations = new();
    private CropLayoutPart? _dragPart;
    private Point _dragOrigin;
    private int _startX, _startY, _startW, _startH;
    private bool _dragResize, _refreshQueued, _buildingPreview;
    private readonly TextBlock _info;
    private readonly TextBox _thickness;
    public CropLayoutPart[] Result { get; private set; } = Array.Empty<CropLayoutPart>();

    public CropLayoutWindow(CropItem crop, BitmapSource? source)
    {
        _crop = crop;
        _source = source;
        _parts = new ObservableCollection<CropLayoutPart>(crop.LayoutParts.Select(p => p with { }));
        Title = "크롭 변형 / 조각 재배치 - " + crop.Name;
        Width = 1140; Height = 760; MinWidth = 760; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(12) };
        Content = root;
        var top = new StackPanel { Margin = new Thickness(0,0,0,8) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        top.Children.Add(new TextBlock { Text = $"원본 {_crop.Width}×{_crop.Height}px · 좌표는 크롭 내부 기준. 각 조각의 원본 영역과 출력 위치/크기/회전(0,90,180,270)을 편집하세요. 원본 마스크 유지 · 미리보기에서 클릭 선택, 드래그 이동, Ctrl+휠 크기 조절, 휠 화면 확대/축소", TextWrapping = TextWrapping.Wrap });
        var tools = new WrapPanel { Margin = new Thickness(0,6,0,0) };
        top.Children.Add(tools);
        tools.Children.Add(new TextBlock { Text = "테두리 두께(px)", VerticalAlignment = VerticalAlignment.Center });
        _thickness = new TextBox { Text = Math.Max(1, Math.Min(crop.Width, crop.Height) / 10).ToString(), Width = 50, Margin = new Thickness(6,0,6,0) };
        tools.Children.Add(_thickness);
        AddButton(tools, "네 변 가로 펼치기", () => MakeEdges(false));
        AddButton(tools, "네 변 세로 펼치기", () => MakeEdges(true));
        AddButton(tools, "조각 추가", () => { _parts.Add(new CropLayoutPart { Width = Math.Max(1,crop.Width), Height = Math.Max(1,crop.Height), OutputWidth = Math.Max(1,crop.Width), OutputHeight = Math.Max(1,crop.Height) }); });
        AddButton(tools, "선택 조각 삭제", () => { if (_grid.SelectedItem is CropLayoutPart p) _parts.Remove(p); RefreshPreview(); });
        AddButton(tools, "원본 복원", () => { _parts.Clear(); RefreshPreview(); });
        AddButton(tools, "미리보기 갱신", RefreshPreview);
        AddButton(tools, "화면 맞춤", FitPreview);
        AddButton(tools, "확대 +", () => SetPreviewZoom(_previewScale.ScaleX*1.25));
        AddButton(tools, "축소 −", () => SetPreviewZoom(_previewScale.ScaleX/1.25));
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,10,0,0) };
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        AddButton(bottom, "취소", () => DialogResult = false);
        AddButton(bottom, "저장", () => { if (!Validate()) return; Result = _parts.Select(p => p with { }).ToArray(); DialogResult = true; });
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 110 });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 170 });
        root.Children.Add(body);
        _grid = new DataGrid { ItemsSource = _parts, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = true, SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(0,0,0,8) };
        foreach (var (name, prop) in new[] { ("원본 X","X"), ("원본 Y","Y"), ("원본 W","Width"), ("원본 H","Height"), ("출력 X","OutputX"), ("출력 Y","OutputY"), ("출력 W","OutputWidth"), ("출력 H","OutputHeight"), ("회전°","Rotation") })
            _grid.Columns.Add(new DataGridTextColumn { Header = name, Binding = new Binding(prop) { Mode = BindingMode.TwoWay, ValidatesOnExceptions = true }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        body.Children.Add(_grid);
        var previewPanel = new DockPanel();
        Grid.SetRow(previewPanel,1); body.Children.Add(previewPanel);
        _info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,5) };
        DockPanel.SetDock(_info,Dock.Top); previewPanel.Children.Add(_info);
        _preview = new Canvas { Background = new SolidColorBrush(Color.FromRgb(38,43,52)), LayoutTransform = _previewScale, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _previewScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _preview, Background = Brushes.DimGray };
        previewPanel.Children.Add(_previewScroll);
        _preview.MouseMove += Preview_MouseMove;
        _preview.MouseLeftButtonUp += (_,_) => EndPreviewDrag();
        _preview.LostMouseCapture += (_,_) => EndPreviewDrag();
        _previewScroll.PreviewMouseWheel += Preview_MouseWheel;
        _grid.SelectionChanged += (_,_) => UpdateSelectionVisuals();
        _grid.CellEditEnding += (_,_) => QueuePreviewRefresh();
        _parts.CollectionChanged += (_,_) => QueuePreviewRefresh();
        Loaded += (_,_) => { RefreshPreview(); FitPreview(); };
        RefreshPreview();
    }

    private static void AddButton(Panel panel, string label, Action action)
    {
        var b = new Button { Content = label, Padding = new Thickness(9,4,9,4), Margin = new Thickness(0,0,6,0) };
        b.Click += (_,_) => action(); panel.Children.Add(b);
    }

    private bool Validate()
    {
        if (!_grid.CommitEdit(DataGridEditingUnit.Cell,true) || !_grid.CommitEdit(DataGridEditingUnit.Row,true) ||
            _parts.Any(p => !CropGeometry.IsValidPart(p,_crop)) || _parts.Count > 64)
        {
            _info.Text = "잘못된 조각 좌표/크기/회전입니다. 원본 범위 내, 출력 16384px 이하, 최대 64개, 회전 0/90/180/270만 허용됩니다.";
            return false;
        }
        return true;
    }

    private void QueuePreviewRefresh()
    {
        if (_refreshQueued || _buildingPreview || _dragPart != null) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() => { _refreshQueued = false; if (_dragPart == null) RefreshPreview(); }), DispatcherPriority.Background);
    }

    private void RefreshPreview()
    {
        if (_buildingPreview || _dragPart != null) return;
        _buildingPreview = true;
        try
        {
            if (!Validate()) return;
            var size = CropGeometry.OutputSize(_crop,_parts.ToArray());
            _preview.Children.Clear();
            _selectionDecorations.Clear();
            _partVisuals.Clear();
            if (_parts.Count == 0)
            {
                _preview.Children.Add(new Image { Width = size.Width, Height = size.Height, Stretch = Stretch.Fill, Source = _source == null ? null : CropGeometry.Render(_crop,_source,Array.Empty<CropLayoutPart>()), IsHitTestVisible = false });
            }
            else
            {
                foreach (var p in _parts)
                {
                    var local = p with { OutputX = 0, OutputY = 0 };
                    var image = new Image { Stretch = Stretch.Fill, Source = _source == null ? null : CropGeometry.Render(_crop,_source,new[] { local }), IsHitTestVisible = false };
                    var visual = new Border { Background = Brushes.Transparent, Child = image, Cursor = Cursors.SizeAll };
                    visual.MouseLeftButtonDown += (_,e) => BeginPreviewDrag(p,e,Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                    _partVisuals[p] = visual;
                    _preview.Children.Add(visual);
                    PositionPart(p);
                }
            }
            UpdateWorkspace(); UpdateSelectionVisuals(); UpdatePreviewInfo();
        }
        finally { _buildingPreview = false; }
    }

    private void PositionPart(CropLayoutPart part)
    {
        if (!_partVisuals.TryGetValue(part,out var visual)) return;
        visual.Width = part.OutputWidth;
        visual.Height = part.OutputHeight;
        Canvas.SetLeft(visual,part.OutputX);
        Canvas.SetTop(visual,part.OutputY);
    }

    private void UpdateSelectionVisuals()
    {
        if (_preview == null) return;
        foreach (var element in _selectionDecorations) _preview.Children.Remove(element);
        _selectionDecorations.Clear();
        var selected = _grid.SelectedItem as CropLayoutPart;
        foreach (var pair in _partVisuals)
        {
            var outline = new System.Windows.Shapes.Rectangle { Width = pair.Key.OutputWidth, Height = pair.Key.OutputHeight, Stroke = ReferenceEquals(pair.Key,selected) ? Brushes.DeepSkyBlue : Brushes.SlateGray, StrokeThickness = 1/_previewScale.ScaleX, IsHitTestVisible = false };
            Canvas.SetLeft(outline,pair.Key.OutputX); Canvas.SetTop(outline,pair.Key.OutputY);
            Panel.SetZIndex(outline,100); _preview.Children.Add(outline); _selectionDecorations.Add(outline);
        }
        if (selected == null || !_partVisuals.ContainsKey(selected)) return;
        var side = 10/_previewScale.ScaleX;
        var handle = new Border { Width = side, Height = side, Background = Brushes.DeepSkyBlue, BorderBrush = Brushes.White, BorderThickness = new Thickness(1/_previewScale.ScaleX), Cursor = Cursors.SizeNWSE };
        Canvas.SetLeft(handle,selected.OutputX+selected.OutputWidth-side/2);
        Canvas.SetTop(handle,selected.OutputY+selected.OutputHeight-side/2);
        Panel.SetZIndex(handle,101);
        handle.MouseLeftButtonDown += (_,e) => BeginPreviewDrag(selected,e,true);
        _preview.Children.Add(handle); _selectionDecorations.Add(handle);
    }

    private void BeginPreviewDrag(CropLayoutPart part, MouseButtonEventArgs e, bool resize)
    {
        if (!Validate()) { e.Handled = true; return; }
        _grid.SelectedItem = part; _grid.ScrollIntoView(part);
        _dragPart = part;
        _dragOrigin = e.GetPosition(_preview);
        _startX = part.OutputX; _startY = part.OutputY;
        _startW = part.OutputWidth; _startH = part.OutputHeight;
        _dragResize = resize;
        _preview.CaptureMouse(); e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragPart is not CropLayoutPart part || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(_preview)-_dragOrigin;
        if (_dragResize)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                part.OutputWidth = Math.Clamp((int)Math.Round(_startW+delta.X),1,16384-part.OutputX);
                part.OutputHeight = Math.Clamp((int)Math.Round(_startH+delta.Y),1,16384-part.OutputY);
            }
            else ResizePart(part,_startW,_startH,Math.Abs(delta.X)>=Math.Abs(delta.Y) ? (_startW+delta.X)/_startW : (_startH+delta.Y)/_startH);
        }
        else
        {
            part.OutputX = Math.Clamp((int)Math.Round(_startX+delta.X),0,16384-part.OutputWidth);
            part.OutputY = Math.Clamp((int)Math.Round(_startY+delta.Y),0,16384-part.OutputHeight);
        }
        PositionPart(part); UpdateWorkspace(); UpdateSelectionVisuals(); UpdatePreviewInfo();
        e.Handled = true;
    }

    private void EndPreviewDrag()
    {
        if (_dragPart == null) return;
        _dragPart = null;
        if (_preview.IsMouseCaptured) _preview.ReleaseMouseCapture();
        _grid.Items.Refresh();
        UpdateSelectionVisuals(); UpdatePreviewInfo();
    }

    private static void ResizePart(CropLayoutPart part,int width,int height,double scale)
    {
        var max = Math.Min((16384-part.OutputX)/(double)width,(16384-part.OutputY)/(double)height);
        var min = Math.Min(max,Math.Max(1.0/width,1.0/height));
        scale = Math.Clamp(scale,min,max);
        part.OutputWidth = Math.Clamp((int)Math.Round(width*scale),1,16384-part.OutputX);
        part.OutputHeight = Math.Clamp((int)Math.Round(height*scale),1,16384-part.OutputY);
    }

    private void Preview_MouseWheel(object sender,MouseWheelEventArgs e)
    {
        if (_dragPart != null) { e.Handled = true; return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && _grid.SelectedItem is CropLayoutPart part && Validate())
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1.01 : 1.10;
            ResizePart(part,part.OutputWidth,part.OutputHeight,e.Delta>0 ? step : 1/step);
            PositionPart(part); _grid.Items.Refresh(); UpdateWorkspace(); UpdateSelectionVisuals(); UpdatePreviewInfo();
        }
        else SetPreviewZoom(_previewScale.ScaleX*(e.Delta>0 ? 1.18 : 1/1.18));
        e.Handled = true;
    }

    private void SetPreviewZoom(double scale)
    {
        _previewScale.ScaleX = _previewScale.ScaleY = Math.Clamp(scale,0.05,16);
        UpdateWorkspace(); UpdateSelectionVisuals(); UpdatePreviewInfo();
    }

    private void FitPreview()
    {
        if (!double.IsFinite(_previewScroll.ViewportWidth) || !double.IsFinite(_previewScroll.ViewportHeight) || _previewScroll.ViewportWidth<=0 || _previewScroll.ViewportHeight<=0) return;
        var size = CropGeometry.OutputSize(_crop,_parts.ToArray());
        SetPreviewZoom(Math.Min(Math.Max(1,_previewScroll.ViewportWidth-32)/size.Width,Math.Max(1,_previewScroll.ViewportHeight-32)/size.Height));
        _previewScroll.ScrollToHorizontalOffset(0); _previewScroll.ScrollToVerticalOffset(0);
    }

    private void UpdateWorkspace()
    {
        var size = CropGeometry.OutputSize(_crop,_parts.ToArray());
        var margin = 32/_previewScale.ScaleX;
        var vw = double.IsFinite(_previewScroll.ViewportWidth) ? _previewScroll.ViewportWidth : 0;
        var vh = double.IsFinite(_previewScroll.ViewportHeight) ? _previewScroll.ViewportHeight : 0;
        _preview.Width = Math.Max(size.Width+margin,Math.Max(1,vw)/_previewScale.ScaleX);
        _preview.Height = Math.Max(size.Height+margin,Math.Max(1,vh)/_previewScale.ScaleY);
    }

    private void UpdatePreviewInfo()
    {
        var size = CropGeometry.OutputSize(_crop,_parts.ToArray());
        _info.Text = $"출력 {size.Width}×{size.Height}px · 조각 {_parts.Count}개 · 화면 확대 {_previewScale.ScaleX*100:0}% · 드래그 이동 / Ctrl+휠 크기 / 휠 화면 확대";
        if (_grid.SelectedItem is CropLayoutPart part) _info.Text += $" · 선택 X:{part.OutputX} Y:{part.OutputY} W:{part.OutputWidth} H:{part.OutputHeight}";
        if (_source == null) _info.Text += " · 현재 캡처 프레임 없음";
    }

    private void MakeEdges(bool vertical)
    {
        var w = _crop.Width; var h = _crop.Height;
        if (!int.TryParse(_thickness.Text, out var t) || t < 1 || 2L*t >= Math.Min(w,h))
        {
            _info.Text = "테두리 두께는 1px 이상, 원본 짧은 변의 절반 미만이어야 합니다."; return;
        }
        _parts.Clear();
        int offset = 0;
        foreach (var (x,y,sw,sh,rot) in new[] { (0,0,w,t,0), (w-t,t,t,h-2*t,270), (0,h-t,w,t,180), (0,t,t,h-2*t,90) })
        {
            var length = rot is 90 or 270 ? sh : sw;
            _parts.Add(new CropLayoutPart { X=x,Y=y,Width=sw,Height=sh, Rotation=(rot+(vertical?90:0))%360,
                OutputX=vertical?0:offset, OutputY=vertical?offset:0, OutputWidth=vertical?t:length, OutputHeight=vertical?length:t });
            offset += length;
        }
        RefreshPreview();
        FitPreview();
    }
}

public partial class MainWindow
{
    private void EditCropLayout(CropItem crop)
    {
        var source = _capture?.GetLatestCrop(new Int32Rect(crop.X,crop.Y,crop.Width,crop.Height));
        var dialog = new CropLayoutWindow(crop,source) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        PushHistoryCheckpoint();
        var oldSize = CropGeometry.OutputSize(crop);
        var scaleX = crop.DisplayWidth / Math.Max(1,oldSize.Width);
        var scaleY = crop.DisplayHeight / Math.Max(1,oldSize.Height);
        crop.LayoutParts = dialog.Result;
        var size = CropGeometry.OutputSize(crop);
        crop.DisplayWidth = Math.Max(0.25,size.Width*scaleX);
        crop.DisplayHeight = Math.Max(0.25,size.Height*scaleY);
        if (string.IsNullOrWhiteSpace(crop.DetachedGroupIdRuntime)) EnsureMainOverlayFitsCrops();
        else EnsureDetachedOverlayFitsGroup(crop.DetachedGroupIdRuntime!);
        RefreshAllOverlays(forceCapture:true);
        SaveSettings();
        UpdateCropThumbnails(force:true);
        StatusText.Text = $"크롭 재배치 저장: {crop.Name} · {size.Width}×{size.Height}";
    }
}
