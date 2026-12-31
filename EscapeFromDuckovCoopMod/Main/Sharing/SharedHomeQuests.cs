using Duckov.Quests;
using Duckov.Quests.UI;
using Duckov.UI;
using Saves;
using QuestTask = Duckov.Quests.Task;
using Object = UnityEngine.Object;

namespace EscapeFromDuckovCoopMod;

internal static class SharedHomeQuests
{
    private static readonly Dictionary<(int quest, int task), object> Baselines = new();
    internal static void Init()
    {
        Quest.onQuestStatusChanged += _ => SharedHome.MarkDirty();
        Quest.onQuestActivated += _ => SharedHome.MarkDirty();
        QuestTask.OnTaskStatusChanged += Changed;
    }
    private static (int, int) Key(QuestTask task) => (task.Master.ID, task.ID);
    internal static void Changed(QuestTask task)
    {
        if (!task || !task.Master || !SharedHome.Active) return;
        if (!SharedHome.Guest) { SharedHome.MarkDirty(); return; }
        var key = Key(task);
        var value = task.GenerateSaveData();
        if (!SharedHome.Applying && Baselines.TryGetValue(key, out var before) && !Equals(before, value))
        {
            var delta = value is int number && before is int previous ? Math.Max(0, number - previous) : 0;
            SharedHome.Request("task", new { quest = task.Master.ID, task = task.ID, delta, value });
        }
        Baselines[key] = value;
    }
    internal static void Reload(bool incremental)
    {
        var manager = QuestManager.Instance;
        if (!manager) return;
        var liveUpdate = incremental && SharedHome.Guest && !SharedHome.Reloading;
        if (liveUpdate)
        {
            try { if (TryApplyProgress(manager)) return; }
            catch (Exception error) { Debug.LogWarning($"[SharedHome] Reloading quest list after progress update failed: {error}"); }
        }

        // The journal matches Quest instances, and the giver clears its selection on a list change.
        // Remember only the ID, never the pooled entry or a Quest about to be destroyed.
        var view = liveUpdate ? View.ActiveView : null;
        var menu = view as ISingleSelectionMenu<QuestEntry>;
        var selected = menu?.GetSelection();
        int? selectedId = selected && selected.Target ? selected.Target.ID : null;
        foreach (var quest in manager.ActiveQuests.Concat(manager.HistoryQuests).Distinct().ToArray())
            if (quest) { quest.gameObject.SetActive(false); Object.Destroy(quest.gameObject); }
        manager.ActiveQuests.Clear();
        manager.HistoryQuests.Clear();
        Baselines.Clear();
        SharedHomeSave.Load(manager);
        foreach (var quest in manager.ActiveQuests)
            foreach (var task in quest.Tasks)
                if (task) Baselines[Key(task)] = task.GenerateSaveData();
        if (AccessTools.Field(typeof(QuestManager), "onQuestListsChanged")?.GetValue(null) is Action<QuestManager> changed)
            changed(manager);
        if (selectedId.HasValue && view && View.ActiveView == view)
        {
            var entry = view.GetComponentsInChildren<QuestEntry>().FirstOrDefault(e => e.Target && e.Target.ID == selectedId.Value);
            if (entry) menu.SetSelection(entry);
        }
    }

    private static bool TryApplyProgress(QuestManager manager)
    {
        var incoming = SavesSystem.Load<QuestManager.SaveData>("Quest", "Data");
        var current = (QuestManager.SaveData)manager.GenerateSaveData();
        if (incoming.completedQuests == null || !current.completedQuests.SequenceEqual(incoming.completedQuests)) return false;

        // Validate both lists before touching live tasks. New quests, completion and rewards
        // must still run the game's load path, including reward initialization and auto-claim.
        var updates = new List<(QuestTask task, object value)>();
        var inspections = new List<(Quest quest, bool value)>();
        bool Check(List<Quest> quests, List<object> before, List<object> after, bool history)
        {
            if (after == null || before.Count != after.Count || quests.Count != after.Count) return false;
            // ActiveQuests sorts by completion on each read. Equal items can swap places
            // even when nothing changed, so indexes are not stable across snapshots.
            var byId = new Dictionary<int, Quest.SaveData>(after.Count);
            foreach (var data in after)
                if (data is not Quest.SaveData next || !byId.TryAdd(next.id, next)) return false;
            foreach (var data in before)
            {
                if (data is not Quest.SaveData old || !byId.Remove(old.id, out var next) ||
                    old.complete != next.complete || next.rewardStatus == null ||
                    !old.rewardStatus.SequenceEqual(next.rewardStatus) || next.taskStatus == null ||
                    old.taskStatus.Count != next.taskStatus.Count) return false;
                if (old.needInspection != next.needInspection)
                {
                    var quest = quests.Find(q => q && q.ID == next.id);
                    if (!quest) return false;
                    inspections.Add((quest, next.needInspection));
                }
                for (var j = 0; j < next.taskStatus.Count; j++)
                {
                    var (id, value) = next.taskStatus[j];
                    var (oldId, previous) = old.taskStatus[j];
                    if (oldId != id) return false;
                    if (Equals(previous, value) && (history ||
                        Baselines.TryGetValue((next.id, id), out var baseline) && Equals(baseline, value))) continue;
                    if (history || !(previous is int && value is int || previous is bool && value is bool)) return false;
                    var task = quests.Find(q => q && q.ID == next.id)?.Tasks.Find(t => t && t.ID == id);
                    if (!task) return false;
                    updates.Add((task, value));
                }
            }
            return true;
        }
        if (!Check(manager.ActiveQuests, current.activeQuestsData, incoming.activeQuestsData, false) ||
            !Check(manager.HistoryQuests, current.historyQuestsData, incoming.historyQuestsData, true)) return false;

        // Task.SetupSaveData updates counters without publishing a new completion or guest request.
        foreach (var (task, value) in updates)
        {
            var finished = task.IsFinished();
            task.SetupSaveData(value);
            // Native task initialization also toggles listeners and objective
            // markers. Restore it when an objective crosses its completion threshold.
            if (finished != task.IsFinished()) return false;
            Baselines[Key(task)] = task.GenerateSaveData();
        }
        foreach (var (quest, value) in inspections) quest.NeedInspection = value;
        if (incoming.everInspectedQuest != null && !current.everInspectedQuest.SequenceEqual(incoming.everInspectedQuest))
        {
            var seen = new HashSet<int>(manager.EverInspectedQuest);
            foreach (var id in incoming.everInspectedQuest)
                if (seen.Add(id)) manager.EverInspectedQuest.Add(id);
        }

        var view = View.ActiveView;
        if (updates.Count == 0 || !view || view is not ISingleSelectionMenu<QuestEntry> menu) return true;
        var selected = menu.GetSelection();
        if (selected && updates.Any(u => u.task.Master == selected.Target)) menu.SetSelection(selected);
        else
            foreach (var entry in view.GetComponentsInChildren<QuestEntry>())
                if (updates.Any(u => u.task.Master == entry.Target)) entry.NotifyRefresh();
        return true;
    }
}
