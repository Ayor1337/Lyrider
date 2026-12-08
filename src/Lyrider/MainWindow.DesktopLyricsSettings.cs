using Lyrider.Services;
using Lyrider.TaskbarWidget;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Lyrider;

public sealed partial class MainWindow
{
    private bool _loadingDesktopLyricsControls = true;
    private bool _changingDesktopPreset;
    private long _desktopPreviewVersion;
    private Grid[]? _desktopSettingsRows;
    private CompositionPropertySet? _desktopPreviewStickyProperties;
    private double _desktopPreviewStickyThreshold = double.MaxValue;
    private Point? _settingsPointerPosition;

    private static readonly (string Tag, string Played, string Unplayed)[] DesktopColorPresets =
    [
        ("Blue", "#4FDFFF", "#FFFFFF"),
        ("Gold", "#FFD166", "#FFF4DC"),
        ("Purple", "#A78BFA", "#EDE9FE"),
        ("Mint", "#6EE7B7", "#ECFDF5")
    ];

    private DesktopLyricsOptions ReadDesktopLyricsDraft() => (_settings.DesktopLyrics with
    {
        Enabled = DesktopLyricsEnabledToggle.IsOn,
        Locked = DesktopLyricsLockedToggle.IsOn,
        HideWhenPaused = DesktopLyricsPauseToggle.IsOn,
        DoubleLineEnabled = SelectedTag(DesktopLyricsLineComboBox, "Double") == "Double",
        TranslationEnabled = DesktopLyricsTranslationToggle.IsOn,
        TextDirection = Enum.Parse<DesktopLyricsTextDirection>(SelectedTag(DesktopLyricsDirectionComboBox, "Horizontal")),
        Alignment = Enum.Parse<DesktopLyricsAlignment>(SelectedTag(DesktopLyricsAlignmentComboBox, "Center")),
        FontSize = DesktopLyricsFontSlider.Value,
        FontWeight = Enum.Parse<DesktopLyricsFontWeight>(SelectedTag(DesktopLyricsFontWeightComboBox, "SemiBold")),
        FontFamily = SelectedTag(DesktopLyricsFontFamilyComboBox, string.Empty),
        StrokeThickness = DesktopLyricsStrokeSlider.Value,
        StrokeColor = ColorHex(DesktopLyricsStrokeColorPicker.Color),
        TextColor = ColorHex(DesktopLyricsColorPicker.Color),
        HighlightColor = ColorHex(DesktopLyricsHighlightColorPicker.Color),
        BackgroundOpacity = DesktopLyricsBackgroundSlider.Value / 100,
        KaraokeEnabled = DesktopLyricsKaraokeToggle.IsOn
    }).Normalize();

    private static Windows.UI.Color ParseDesktopColor(string hex)
    {
        var rgb = Convert.ToUInt32(hex[1..], 16);
        return ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private void LoadDesktopLyricsControls()
    {
        _loadingDesktopLyricsControls = true;
        try
        {
            var options = _settings.DesktopLyrics;
            DesktopLyricsEnabledToggle.IsOn = options.Enabled;
            DesktopLyricsLockedToggle.IsOn = options.Locked;
            DesktopLyricsPauseToggle.IsOn = options.HideWhenPaused;
            DesktopLyricsTranslationToggle.IsOn = options.ShowTranslation;
            DesktopLyricsKaraokeToggle.IsOn = options.KaraokeEnabled;
            SelectByTag(DesktopLyricsLineComboBox, options.ShowDoubleLine ? "Double" : "Single");
            SelectByTag(DesktopLyricsDirectionComboBox, options.TextDirection.ToString());
            SelectByTag(DesktopLyricsAlignmentComboBox, options.EffectiveAlignment.ToString());
            SelectByTag(DesktopLyricsFontWeightComboBox, options.FontWeight.ToString());
            LoadDesktopFontFamilies(options.FontFamily);
            DesktopLyricsFontSlider.Value = DesktopLyricsFontNumberBox.Value = options.FontSize;
            DesktopLyricsStrokeSlider.Value = DesktopLyricsStrokeNumberBox.Value = options.StrokeThickness;
            DesktopLyricsBackgroundSlider.Value = options.BackgroundOpacity * 100;
            DesktopLyricsBackgroundValueText.Text = FormatPercent(DesktopLyricsBackgroundSlider.Value);
            DesktopLyricsHighlightColorPicker.Color = ParseDesktopColor(options.HighlightColor);
            DesktopLyricsColorPicker.Color = ParseDesktopColor(options.TextColor);
            DesktopLyricsStrokeColorPicker.Color = ParseDesktopColor(options.StrokeColor);
            DesktopLyricsHighlightColorPreview.Background = new SolidColorBrush(DesktopLyricsHighlightColorPicker.Color);
            DesktopLyricsColorPreview.Background = new SolidColorBrush(DesktopLyricsColorPicker.Color);
            DesktopLyricsStrokeColorPreview.Background = new SolidColorBrush(DesktopLyricsStrokeColorPicker.Color);
            SelectMatchingDesktopPreset();
        }
        finally { _loadingDesktopLyricsControls = false; }
        RefreshDesktopLyricsPreview();
    }

    private void LoadDesktopFontFamilies(string? selected)
    {
        var items = DesktopLyricsFontFamilyComboBox.Items;
        if (items.Count == 0)
        {
            items.Add(new ComboBoxItem
            {
                Tag = string.Empty,
                Content = AppText.Get($"默认（{DesktopLyricsFonts.DefaultFamily}）", $"Default ({DesktopLyricsFonts.DefaultFamily})")
            });
            try
            {
                foreach (var font in DesktopLyricsFonts.GetInstalled())
                    items.Add(new ComboBoxItem { Tag = font.Name, Content = font.DisplayName });
            }
            catch (Exception)
            {
                // 枚举系统字体失败时只保留默认项和已保存的字体。
            }
        }

        // 已保存但当前未安装的字体仍保留为可选项，避免打开设置就把它清掉。
        if (!string.IsNullOrWhiteSpace(selected) && !items.OfType<ComboBoxItem>()
            .Any(item => string.Equals(item.Tag as string, selected, StringComparison.OrdinalIgnoreCase)))
        {
            items.Insert(1, new ComboBoxItem { Tag = selected, Content = selected });
        }
        SelectByTag(DesktopLyricsFontFamilyComboBox, selected ?? string.Empty);
    }

    private void UpdateDesktopLyricsSettingsLayout()
    {
        if (DesktopLyricsSettingsSection is null) return;
        _desktopSettingsRows ??= FindSettingsGroupRows(DesktopLyricsSettingsSection).ToArray();
        // 与其他设置行一致：窄窗口时把右侧控件移到文字下方。
        var stacked = RootGrid.ActualWidth < 720;
        foreach (var row in _desktopSettingsRows)
        {
            if (row.Children.Count < 2) continue;
            row.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 260);
            Grid.SetColumn((FrameworkElement)row.Children[1], stacked ? 0 : 1);
            Grid.SetRow((FrameworkElement)row.Children[1], stacked ? 1 : 0);
        }
    }

    // 分组卡片里的标题行和子项行在 XAML 中用 Tag="SettingsGroupRow" 标记。
    private static IEnumerable<Grid> FindSettingsGroupRows(UIElement element)
    {
        if (element is Grid { Tag: "SettingsGroupRow" } row) yield return row;
        IEnumerable<UIElement> children = element switch
        {
            Panel panel => panel.Children,
            Border { Child: { } child } => new[] { child },
            _ => Array.Empty<UIElement>()
        };
        foreach (var child in children)
            foreach (var found in FindSettingsGroupRows(child))
                yield return found;
    }

    private void InitializeDesktopPreviewSticky()
    {
        var visual = ElementCompositionPreview.GetElementVisual(DesktopLyricsPreviewSticky);
        ElementCompositionPreview.SetIsTranslationEnabled(DesktopLyricsPreviewSticky, true);
        _desktopPreviewStickyProperties = visual.Compositor.CreatePropertySet();
        _desktopPreviewStickyProperties.InsertScalar("Threshold", 1e6f);
        // 在合成线程上跟随滚动位置，避免 ViewChanged 回调滞后导致吸顶时抖动。
        var sticky = visual.Compositor.CreateExpressionAnimation(
            "Vector3(0, Max(0, -scroll.Translation.Y - sticky.Threshold), 0)");
        sticky.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(SettingsContentScrollViewer));
        sticky.SetReferenceParameter("sticky", _desktopPreviewStickyProperties);
        visual.StartAnimation("Translation", sticky);

        SettingsContentScrollViewer.ViewChanged += (_, _) => UpdateDesktopPreviewStickyState();
        DesktopLyricsSettingsSection.SizeChanged += (_, _) => UpdateDesktopPreviewStickyThreshold();
        DesktopLyricsPreviewCard.SizeChanged += (_, _) => UpdateDesktopPreviewStickyThreshold();
        // 吸顶后卡片不参与命中测试，指针事件落到下面的设置项再冒泡上来，所以要连已处理的事件一起监听。
        SettingsContentScrollViewer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            _settingsPointerPosition = e.GetCurrentPoint(SettingsContentScrollViewer).Position;
            UpdateDesktopPreviewStickyState();
        }), true);
        SettingsContentScrollViewer.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) =>
        {
            _settingsPointerPosition = null;
            UpdateDesktopPreviewStickyState();
        }), true);
    }

    private void UpdateDesktopPreviewStickyThreshold()
    {
        if (_desktopPreviewStickyProperties is null || DesktopLyricsSettingsSection.Visibility != Visibility.Visible) return;
        var top = DesktopLyricsPreviewCard.TransformToVisual(SettingsSectionsPanel).TransformPoint(default).Y;
        // 标题行照常滚走，从分隔线以下的预览图区域开始贴顶。
        _desktopPreviewStickyThreshold = top + DesktopLyricsPreviewHeader.ActualHeight + 1;
        _desktopPreviewStickyProperties.InsertScalar("Threshold", (float)_desktopPreviewStickyThreshold);
        UpdateDesktopPreviewStickyState();
    }

    private void UpdateDesktopPreviewStickyState()
    {
        if (_desktopPreviewStickyProperties is null) return;
        var stuck = DesktopLyricsSettingsSection.Visibility == Visibility.Visible
            && SettingsContentScrollViewer.VerticalOffset > _desktopPreviewStickyThreshold;
        // 吸顶时预览只用来看，鼠标操作交给被它盖住的设置项；悬浮时淡出以便看清下面的内容。
        DesktopLyricsPreviewCard.IsHitTestVisible = !stuck;
        DesktopLyricsPreviewStickyBackground.Opacity = stuck ? 1 : 0;
        DesktopLyricsPreviewCard.Opacity = stuck && IsPointerOverStickyPreview() ? 0.12 : 1;
    }

    private bool IsPointerOverStickyPreview()
    {
        if (_settingsPointerPosition is not { } pointer) return false;
        var left = DesktopLyricsPreviewCard.TransformToVisual(SettingsContentScrollViewer).TransformPoint(default).X;
        var visibleHeight = DesktopLyricsPreviewCard.ActualHeight - DesktopLyricsPreviewHeader.ActualHeight - 1;
        return pointer.X >= left && pointer.X <= left + DesktopLyricsPreviewCard.ActualWidth
            && pointer.Y >= 0 && pointer.Y <= visibleHeight;
    }

    private void SyncDesktopLyricsQuickSettings(DesktopLyricsOptions previous)
    {
        var draft = ReadDesktopLyricsDraft();
        var options = _settings.DesktopLyrics;
        var wasLoading = _loadingDesktopLyricsControls;
        _loadingDesktopLyricsControls = true;
        try
        {
            if (draft.Enabled == previous.Enabled) DesktopLyricsEnabledToggle.IsOn = options.Enabled;
            if (draft.Locked == previous.Locked) DesktopLyricsLockedToggle.IsOn = options.Locked;
            if (draft.FontSize == previous.FontSize)
                DesktopLyricsFontSlider.Value = DesktopLyricsFontNumberBox.Value = options.FontSize;
            if (draft.ShowDoubleLine == previous.ShowDoubleLine)
                SelectByTag(DesktopLyricsLineComboBox, options.ShowDoubleLine ? "Double" : "Single");
            if (draft.EffectiveAlignment == previous.EffectiveAlignment)
                SelectByTag(DesktopLyricsAlignmentComboBox, options.EffectiveAlignment.ToString());
            if (draft.TextDirection == previous.TextDirection)
                SelectByTag(DesktopLyricsDirectionComboBox, options.TextDirection.ToString());
            if (draft.ShowTranslation == previous.ShowTranslation) DesktopLyricsTranslationToggle.IsOn = options.ShowTranslation;
            if (draft.KaraokeEnabled == previous.KaraokeEnabled) DesktopLyricsKaraokeToggle.IsOn = options.KaraokeEnabled;
        }
        finally { _loadingDesktopLyricsControls = wasLoading; }
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsSettingChanged(object sender, RoutedEventArgs e) => RefreshDesktopLyricsPreview();

    private void SelectMatchingDesktopPreset()
    {
        var played = ColorHex(DesktopLyricsHighlightColorPicker.Color);
        var unplayed = ColorHex(DesktopLyricsColorPicker.Color);
        var tag = DesktopColorPresets.FirstOrDefault(item => item.Played == played && item.Unplayed == unplayed).Tag;
        _changingDesktopPreset = true;
        // 颜色不属于任何预设时不选中色块，相当于自定义。
        try { DesktopLyricsPresetGridView.SelectedItem = DesktopLyricsPresetGridView.Items.OfType<FrameworkElement>().FirstOrDefault(item => tag is not null && Equals(item.Tag, tag)); }
        finally { _changingDesktopPreset = false; }
    }

    private void DesktopLyricsPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDesktopLyricsControls || _changingDesktopPreset) return;
        if ((DesktopLyricsPresetGridView.SelectedItem as FrameworkElement)?.Tag is not string tag) return;
        var preset = DesktopColorPresets.First(item => item.Tag == tag);
        _changingDesktopPreset = true;
        try
        {
            DesktopLyricsHighlightColorPicker.Color = ParseDesktopColor(preset.Played);
            DesktopLyricsColorPicker.Color = ParseDesktopColor(preset.Unplayed);
        }
        finally { _changingDesktopPreset = false; }
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsHighlightColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (DesktopLyricsHighlightColorPreview is not null)
            DesktopLyricsHighlightColorPreview.Background = new SolidColorBrush(args.NewColor);
        DesktopLyricsCustomColorChanged();
    }

    private void DesktopLyricsColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (DesktopLyricsColorPreview is not null)
            DesktopLyricsColorPreview.Background = new SolidColorBrush(args.NewColor);
        DesktopLyricsCustomColorChanged();
    }

    private void DesktopLyricsCustomColorChanged()
    {
        if (_loadingDesktopLyricsControls || _changingDesktopPreset) return;
        SelectMatchingDesktopPreset();
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsStrokeColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (DesktopLyricsStrokeColorPreview is not null)
            DesktopLyricsStrokeColorPreview.Background = new SolidColorBrush(args.NewColor);
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsFontSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (DesktopLyricsFontNumberBox is not null) DesktopLyricsFontNumberBox.Value = e.NewValue;
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsFontNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (DesktopLyricsFontSlider is not null && double.IsFinite(args.NewValue))
            DesktopLyricsFontSlider.Value = Math.Clamp(args.NewValue, 16, 72);
    }

    private void DesktopLyricsStrokeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (DesktopLyricsStrokeNumberBox is not null) DesktopLyricsStrokeNumberBox.Value = e.NewValue;
        RefreshDesktopLyricsPreview();
    }

    private void DesktopLyricsStrokeNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (DesktopLyricsStrokeSlider is not null && double.IsFinite(args.NewValue))
            DesktopLyricsStrokeSlider.Value = Math.Clamp(args.NewValue, 0, 8);
    }

    private void DesktopLyricsBackgroundSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (DesktopLyricsBackgroundValueText is not null) DesktopLyricsBackgroundValueText.Text = FormatPercent(e.NewValue);
        RefreshDesktopLyricsPreview();
    }

    private async void RefreshDesktopLyricsPreview()
    {
        if (_loadingDesktopLyricsControls || _changingDesktopPreset || DesktopLyricsPreviewImage is null) return;
        var version = ++_desktopPreviewVersion;
        try
        {
            await Task.Delay(100, _lifetimeCancellation.Token);
            if (version != _desktopPreviewVersion) return;
            var translated = SelectedTag(DesktopLyricsPreviewSceneComboBox, "Lyrics") == "Translation";
            var state = new DesktopLyricsState("歌词示例", true, false,
                translated ? "Stay with me 2026" : "让旋律陪你走过每一天",
                translated ? "让旋律陪你走过每一天" : null,
                translated ? "Until the morning comes" : "下一句也有自己的颜色",
                new DesktopLyricsTiming([new(0, 10, 0, 1)], 3.5, 0), IsChineseSong: !translated);
            var bytes = await _desktopLyricsHost.RenderPreviewAsync(ReadDesktopLyricsDraft(), state, 0.35);
            if (version != _desktopPreviewVersion || _lifetimeCancellation.IsCancellationRequested) return;
            using var stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter();
            writer.WriteBytes(bytes);
            await stream.WriteAsync(writer.DetachBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (version != _desktopPreviewVersion || _lifetimeCancellation.IsCancellationRequested) return;
            DesktopLyricsPreviewImage.Source = bitmap;
            DesktopLyricsPreviewStatusText.Text = string.Empty;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (version == _desktopPreviewVersion && !_lifetimeCancellation.IsCancellationRequested)
                DesktopLyricsPreviewStatusText.Text = AppText.Get("预览暂时无法显示，请重新调整设置。", "Preview is unavailable. Adjust a setting to try again.");
        }
    }
}
