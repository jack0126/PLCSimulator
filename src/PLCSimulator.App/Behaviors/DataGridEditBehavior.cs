using System.Windows;
using System.Windows.Controls;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// DataGrid 编辑跟踪：编辑开始时将行 ViewModel 的 IsEditing 设为 true，编辑结束时设为 false。
/// 通过附加属性挂载，替代 View code-behind 里的 BeginningEdit / CellEditEnding 事件处理器。
/// 目标行需定义 public bool IsEditing { get; set; }（RegisterRow 具备此签名）。
/// </summary>
public static class DataGridEditBehavior
{
    public static readonly DependencyProperty TrackEditingProperty =
        DependencyProperty.RegisterAttached(
            "TrackEditing",
            typeof(bool),
            typeof(DataGridEditBehavior),
            new PropertyMetadata(false, OnTrackEditingChanged));

    public static bool GetTrackEditing(DependencyObject d) => (bool)d.GetValue(TrackEditingProperty);

    public static void SetTrackEditing(DependencyObject d, bool value) => d.SetValue(TrackEditingProperty, value);

    private static void OnTrackEditingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            grid.BeginningEdit += OnBeginningEdit;
            grid.CellEditEnding += OnCellEditEnding;
        }
        else
        {
            grid.BeginningEdit -= OnBeginningEdit;
            grid.CellEditEnding -= OnCellEditEnding;
        }
    }

    private static void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is RegisterRow row)
        {
            row.IsEditing = true;
        }
    }

    private static void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is RegisterRow row)
        {
            row.IsEditing = false;
        }
    }
}
