using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// DataGrid 编辑跟踪：编辑开始时将行 ViewModel 的 IsEditing 设为 true，编辑结束时设为 false。
/// 通过附加属性挂载，替代 View code-behind 里的 BeginningEdit / CellEditEnding 事件处理器。
/// 目标行需定义 public bool IsEditing { get; set; }（RegisterRow 具备此签名）。
/// </summary>
public sealed class DataGridEditBehavior
{
    public static readonly AttachedProperty<bool> TrackEditingProperty =
        AvaloniaProperty.RegisterAttached<DataGridEditBehavior, DataGrid, bool>("TrackEditing", false);

    public static bool GetTrackEditing(DataGrid d) => d.GetValue(TrackEditingProperty);

    public static void SetTrackEditing(DataGrid d, bool value) => d.SetValue(TrackEditingProperty, value);

    private sealed class ChangedObserver : IObserver<AvaloniaPropertyChangedEventArgs<bool>>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(AvaloniaPropertyChangedEventArgs<bool> args)
        {
            if (args.Sender is not DataGrid grid)
            {
                return;
            }

            if (args.NewValue.HasValue && args.NewValue.Value)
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
    }

    static DataGridEditBehavior()
    {
        TrackEditingProperty.Changed.Subscribe(new ChangedObserver());
    }

    private static void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        // Avalonia DataGridRow 无 Item 属性，行元素的 DataContext 即行数据对象
        if (e.Row.DataContext is RegisterRow row)
        {
            row.IsEditing = true;
        }
    }

    private static void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.DataContext is RegisterRow row)
        {
            row.IsEditing = false;
        }
    }
}
