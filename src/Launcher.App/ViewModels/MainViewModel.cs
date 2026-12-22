using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;
using Launcher.Core.Models;
using Launcher.Core.Services;
using Launcher.App.Services;

namespace Launcher.App.ViewModels;

public sealed class GroupViewModel(Group group, int index)
{
    public Group Model { get; } = group;
    public string Id => Model.Id;
    public string Name => Model.Name;

    /// <summary>左侧分区栏上显示的快捷键提示（Ctrl+1 到 Ctrl+9）。</summary>
    public string Shortcut => index < 9 ? $"Ctrl+{index + 1}" : "";
}

public sealed class ItemTileViewModel(Item item, ImageSource? icon, int iconSize)
{
    public Item Model { get; } = item;
    public string Name => Model.Name;
    public ImageSource? Icon { get; } = icon;
    public bool HasIcon => Icon is not null;
    public double IconSize { get; } = iconSize;

    /// <summary>没有图标时显示名字的第一个字。</summary>
    public string Initial => string.IsNullOrEmpty(Model.Name) ? "?" : char.ToUpperInvariant(Model.Name[0]).ToString();

    public string Badge => Model.Type switch
    {
        ItemTypes.AiWeb => "AI",
        ItemTypes.AiPrompt => "提示词",
        _ => "",
    };
    public bool HasBadge => Badge.Length > 0;

    public string ToolTip => string.IsNullOrWhiteSpace(Model.Target)
        ? $"{Model.Name}（{Model.Type}）"
        : $"{Model.Name}\n{Model.Target}";

    /// <summary>名字下面那一行的宽度，图标两侧留一点空。</summary>
    public double TileWidth => IconSize + 40;
}

public sealed class MainViewModel : ObservableObject
{
    private readonly IconProvider _icons;
    private LauncherConfig _config = new();
    private GroupViewModel? _selectedGroup;
    private string _status = "";
    private bool _statusIsError;

    public MainViewModel(IconProvider icons)
    {
        _icons = icons;
    }

    public ObservableCollection<GroupViewModel> Groups { get; } = [];
    public ObservableCollection<ItemTileViewModel> Items { get; } = [];

    public LauncherConfig Config => _config;

    public GroupViewModel? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (SetField(ref _selectedGroup, value))
                RefreshItems();
        }
    }

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetField(ref _statusIsError, value);
    }

    public int Columns => _config.Settings.Columns;
    public int IconSize => _config.Settings.IconSize;

    /// <summary>网格区域宽度：列数 × 每格宽度。</summary>
    public double GridWidth => Columns * (IconSize + 40 + 8);

    public void Apply(LauncherConfig config, IReadOnlyList<string> warnings)
    {
        _config = config;
        _icons.Clear();

        var previousId = _selectedGroup?.Id;
        Groups.Clear();
        for (var i = 0; i < config.Groups.Count; i++)
            Groups.Add(new GroupViewModel(config.Groups[i], i));

        _selectedGroup = Groups.FirstOrDefault(g => g.Id == previousId) ?? Groups.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(IconSize));
        OnPropertyChanged(nameof(GridWidth));
        RefreshItems();

        if (warnings.Count > 0)
            ShowStatus(string.Join("；", warnings), isError: true);
        else
            ClearStatus();
    }

    public void SelectGroupByIndex(int index)
    {
        if (index >= 0 && index < Groups.Count)
            SelectedGroup = Groups[index];
    }

    public void ShowStatus(string message, bool isError)
    {
        Status = message;
        StatusIsError = isError;
    }

    public void ClearStatus() => ShowStatus("", false);

    private void RefreshItems()
    {
        Items.Clear();
        if (_selectedGroup is null) return;
        foreach (var item in ConfigService.ItemsForGroup(_config, _selectedGroup.Id))
            Items.Add(new ItemTileViewModel(item, _icons.GetIcon(item), IconSize));
    }
}
