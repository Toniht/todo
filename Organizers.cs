using System.Windows;
using System.Windows.Controls;

namespace PersonalPlanner;

// Small dialogs for creating and editing lists, folders and tags. Each returns the saved item or null when cancelled.
internal static class Organizers
{
    internal static TaskList? NewList(Window owner, ScheduleService schedule) => EditList(owner, schedule, null);

    internal static TaskList? EditList(Window owner, ScheduleService schedule, TaskList? existing)
    {
        var editor = new Editors.Editor(owner, existing is null ? "新建清单" : "编辑清单", 400);
        var name = editor.Input("清单名称", existing?.Name ?? "", 60);
        var colors = Editors.ColorOptions(existing?.Color);
        editor.Add("颜色（可选）", colors);
        var folders = schedule.State.FolderItems.ToArray();
        var folderIndex = Array.FindIndex(folders, folder => folder.Id == existing?.FolderId);
        var folderCombo = editor.Select("所在文件夹（可选）", ["不在文件夹中", .. folders.Select(folder => folder.Name)], folderIndex < 0 ? 0 : folderIndex + 1, 200);
        TaskList? result = null;
        editor.Show(() =>
        {
            var trimmed = Organization.NormalizeName(name.Text);
            if (trimmed.Length == 0) return editor.Error("请输入清单名称。");
            if (Organization.NameTaken(schedule.Lists.Select(list => list.Name), trimmed, existing?.Name)) return editor.Error("已有同名的清单，请换一个名称。");
            var chosen = folderCombo.SelectedIndex - 1;
            var list = new TaskList(existing?.Id ?? Guid.NewGuid(), trimmed, chosen >= 0 && chosen < folders.Length ? folders[chosen].Id : null, Editors.SelectedColor(colors));
            if (!Ui.TryAction(() => schedule.SaveList(list), owner)) return false;
            result = list;
            return true;
        }, acceptLabel: existing is null ? "创建" : "保存", focus: name);
        return result;
    }

    internal static bool DeleteList(Window owner, ScheduleService schedule, TaskList list)
    {
        var count = schedule.State.Todos.Count(todo => todo.ListId == list.Id);
        var message = count == 0 ? $"确定删除清单「{list.Name}」？" : $"确定删除清单「{list.Name}」？其中的 {count} 项任务会保留在「全部」中，不再属于任何清单。";
        return Ui.Confirm(owner, message + "可以在主窗口撤销。", "删除清单") && Ui.TryAction(() => schedule.DeleteList(list.Id), owner);
    }

    internal static ListFolder? NewFolder(Window owner, ScheduleService schedule) => EditFolder(owner, schedule, null);

    internal static ListFolder? EditFolder(Window owner, ScheduleService schedule, ListFolder? existing)
    {
        var editor = new Editors.Editor(owner, existing is null ? "新建清单文件夹" : "重命名文件夹", 360);
        var name = editor.Input("文件夹名称", existing?.Name ?? "", 60);
        ListFolder? result = null;
        editor.Show(() =>
        {
            var trimmed = Organization.NormalizeName(name.Text);
            if (trimmed.Length == 0) return editor.Error("请输入文件夹名称。");
            if (Organization.NameTaken(schedule.Folders.Select(folder => folder.Name), trimmed, existing?.Name)) return editor.Error("已有同名的文件夹，请换一个名称。");
            var folder = new ListFolder(existing?.Id ?? Guid.NewGuid(), trimmed);
            if (!Ui.TryAction(() => schedule.SaveFolder(folder), owner)) return false;
            result = folder;
            return true;
        }, acceptLabel: existing is null ? "创建" : "保存", focus: name);
        return result;
    }

    internal static bool DeleteFolder(Window owner, ScheduleService schedule, ListFolder folder)
    {
        var count = schedule.State.ListItems.Count(list => list.FolderId == folder.Id);
        var message = count == 0 ? $"确定删除文件夹「{folder.Name}」？"
            : $"确定删除文件夹「{folder.Name}」？其中的 {count} 个清单会移到清单区顶部，任务不受影响。";
        return Ui.Confirm(owner, message + "可以在主窗口撤销。", "删除文件夹") && Ui.TryAction(() => schedule.DeleteFolder(folder.Id), owner);
    }

    internal static Tag? NewTag(Window owner, ScheduleService schedule) => EditTag(owner, schedule, null);

    internal static Tag? EditTag(Window owner, ScheduleService schedule, Tag? existing)
    {
        var editor = new Editors.Editor(owner, existing is null ? "新建标签" : "编辑标签", 400);
        var name = editor.Input("标签名称", existing?.Name ?? "", 40);
        var colors = Editors.ColorOptions(existing?.Color);
        editor.Add("颜色（可选）", colors);
        Tag? result = null;
        editor.Show(() =>
        {
            var trimmed = Organization.NormalizeName(name.Text);
            if (trimmed.Length == 0) return editor.Error("请输入标签名称。");
            if (Organization.NameTaken(schedule.Tags.Select(tag => tag.Name), trimmed, existing?.Name)) return editor.Error("已有同名的标签，请换一个名称。");
            var tag = new Tag(existing?.Id ?? Guid.NewGuid(), trimmed, Editors.SelectedColor(colors));
            if (!Ui.TryAction(() => schedule.SaveTag(tag), owner)) return false;
            result = tag;
            return true;
        }, acceptLabel: existing is null ? "创建" : "保存", focus: name);
        return result;
    }

    internal static bool DeleteTag(Window owner, ScheduleService schedule, Tag tag)
    {
        var count = schedule.State.Todos.Count(todo => todo.HasTag(tag.Id));
        var message = count == 0 ? $"确定删除标签「{tag.Name}」？" : $"确定删除标签「{tag.Name}」？它会从 {count} 项任务上移除，任务本身保留。";
        return Ui.Confirm(owner, message + "可以在主窗口撤销。", "删除标签") && Ui.TryAction(() => schedule.DeleteTag(tag.Id), owner);
    }

    internal static void MoveListToFolder(Window owner, ScheduleService schedule, TaskList list, UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var none = new MenuItem { Header = "不在文件夹中", IsChecked = list.FolderId is null };
        none.Click += (_, _) => Ui.TryAction(() => schedule.SaveList(list with { FolderId = null }), owner);
        menu.Items.Add(none);
        foreach (var folder in schedule.State.FolderItems)
        {
            var item = new MenuItem { Header = folder.Name, IsChecked = folder.Id == list.FolderId };
            var id = folder.Id;
            item.Click += (_, _) => Ui.TryAction(() => schedule.SaveList(list with { FolderId = id }), owner);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var create = new MenuItem { Header = "新建文件夹…" };
        create.Click += (_, _) =>
        {
            if (EditFolder(owner, schedule, null) is { } created) Ui.TryAction(() => schedule.SaveList(list with { FolderId = created.Id }), owner);
        };
        menu.Items.Add(create);
        menu.IsOpen = true;
    }
}
