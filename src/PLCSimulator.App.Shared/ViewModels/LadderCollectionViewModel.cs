using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>左侧列表中的一个梯形图集合项：包装核心 LadderProgram，名称改动同步回模型并标记未保存。</summary>
public partial class LadderCollectionViewModel : ObservableObject
{
    private readonly Action<LadderCollectionViewModel>? _onRenamed;

    /// <summary>包装核心模型与当前已落盘文件名；onRenamed 在改名后标记未保存（保存时含文件改名）。</summary>
    public LadderCollectionViewModel(LadderProgram model, string? savedName, Action<LadderCollectionViewModel>? onRenamed = null)
    {
        Model = model;
        SavedName = savedName;
        _onRenamed = onRenamed;
        _name = model.Name;
    }

    /// <summary>核心层集合模型（引擎直接扫描该对象）。</summary>
    public LadderProgram Model { get; }

    /// <summary>当前已落盘的文件名（无扩展名）；保存成功后由 Persist 更新。</summary>
    internal string? SavedName { get; set; }

    /// <summary>集合名称（左侧列表显示；改动同步回模型并标记未保存，空名取消改名）。</summary>
    [ObservableProperty]
    private string _name;

    /// <summary>内容有未保存的修改：为 true 时列表项显示"保存"按钮，点击保存命令落盘后复位（字段须为 private，生成 public 属性供 WPF 绑定）。</summary>
    [ObservableProperty]
    private bool _isDirty;

    partial void OnNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            // 空名取消改名：回填模型中的原名（回填重入在下方相等判断处短路，不再落盘）
            Name = Model.Name;
            return;
        }
        if (value == Model.Name)
        {
            return; // 名称未实际变化（含取消改名后的回填重入），不重复持久化
        }
        Model.Name = value;
        _onRenamed?.Invoke(this);
    }
}
