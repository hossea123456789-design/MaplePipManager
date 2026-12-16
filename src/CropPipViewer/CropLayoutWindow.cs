using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CropPipViewer;

internal sealed class CropLayoutWindow : Window
{
    private readonly CropItem _crop;
    private readonly BitmapSource? _source;
    private readonly ObservableCollection<CropLayoutPart> _parts;
    private readonly DataGrid _grid;
    private readonly Image _preview;
    private readonly TextBlock _info;
    private readonly TextBox _thickness;
    public CropLayoutPart[] Result { get; private set; } = Array.Empty<CropLayoutPart>();

    public CropLayoutWindow(CropItem crop, BitmapSource? source)
    {
        _crop = crop;
        _source = source;
        _parts = new ObservableCollection<CropLayoutPart>(crop.LayoutParts.Select(p => p with { }));
        Title = "크롭 변형 / 조각 재배치 - " + crop.Name;
        Width = 1050; Height = 640; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(12) };
        Content = root;
        var top = new StackPanel { Margin = new Thickness(0,0,0,8) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        top.Children.Add(new TextBlock { Text = $"원본 {_crop.Width}×{_crop.Height}px · 좌표는 크롭 내부 기준. 각 조각의 원본 영역과 출력 위치/크기/회전(0,90,180,270)을 편집하세요. 원본 마스크는 유지됩니다.", TextWrapping = TextWrapping.Wrap });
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
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,10,0,0) };
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        AddButton(bottom, "취소", () => DialogResult = false);
        AddButton(bottom, "저장", () => { if (!Validate()) return; Result = _parts.Select(p => p with { }).ToArray(); DialogResult = true; });
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(body);
        _grid = new DataGrid { ItemsSource = _parts, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = true, SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(0,0,0,8) };
        foreach (var (name, prop) in new[] { ("원본 X","X"), ("원본 Y","Y"), ("원본 W","Width"), ("원본 H","Height"), ("출력 X","OutputX"), ("출력 Y","OutputY"), ("출력 W","OutputWidth"), ("출력 H","OutputHeight"), ("회전°","Rotation") })
            _grid.Columns.Add(new DataGridTextColumn { Header = name, Binding = new Binding(prop) { Mode = BindingMode.TwoWay, ValidatesOnExceptions = true }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        body.Children.Add(_grid);
        var previewPanel = new DockPanel();
        Grid.SetRow(previewPanel,1); body.Children.Add(previewPanel);
        _info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,5) };
        DockPanel.SetDock(_info,Dock.Top); previewPanel.Children.Add(_info);
        _preview = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        previewPanel.Children.Add(new Border { Background = Brushes.DimGray, Child = _preview, Padding = new Thickness(5) });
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

    private void RefreshPreview()
    {
        if (!Validate()) return;
        var parts = _parts.ToArray();
        var size = CropGeometry.OutputSize(_crop,parts);
        _info.Text = $"출력 {size.Width}×{size.Height}px · 조각 {parts.Length}개" + (_source == null ? " · 현재 캡처 프레임 없음" : "");
        _preview.Source = _source == null ? null : CropGeometry.Render(_crop,_source,parts);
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
        crop.LayoutParts = dialog.Result;
        var size = CropGeometry.OutputSize(crop);
        crop.DisplayWidth = size.Width;
        crop.DisplayHeight = size.Height;
        if (string.IsNullOrWhiteSpace(crop.DetachedGroupIdRuntime)) EnsureMainOverlayFitsCrops();
        else EnsureDetachedOverlayFitsGroup(crop.DetachedGroupIdRuntime!);
        RefreshAllOverlays(forceCapture:true);
        SaveSettings();
        UpdateCropThumbnails(force:true);
        StatusText.Text = $"크롭 재배치 저장: {crop.Name} · {size.Width}×{size.Height}";
    }
}
