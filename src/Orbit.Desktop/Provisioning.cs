using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Contracts;

namespace Orbit.Desktop;

public partial class Dashboard
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OnlyJava), nameof(OnlineCore), nameof(CustomCore),
        nameof(ChooseBuild), nameof(UseDownload), nameof(ShowMcdr))]
    private int engineIndex;
    [ObservableProperty] private string target = "";
    [ObservableProperty] private string customJar = "";
    [ObservableProperty] private string gameVersion = "1.21.1";
    [ObservableProperty] private string buildNumber = "";
    [ObservableProperty] private string serverPort = "25565";
    [ObservableProperty] private string heap = "1024";
    [ObservableProperty] private string extraJvm = "";
    [ObservableProperty] private string newJava = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UseDownload))] private bool includeJava;
    [ObservableProperty] private string javaMajor = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMcdr))] private bool useMcdr;
    [ObservableProperty] private string basePython = "";
    [ObservableProperty] private string mcdrVersion = "2.15.7";
    [ObservableProperty] private string handlerName = "vanilla_handler";
    [ObservableProperty] private bool approved;
    [ObservableProperty] private bool eula;
    [ObservableProperty] private bool planned;
    [ObservableProperty] private bool installing;
    [ObservableProperty] private string planText = "";
    [ObservableProperty] private string installStatus = "";
    public bool OnlyJava => EngineIndex == 4;
    public bool OnlineCore => EngineIndex is >= 0 and <= 2;
    public bool CustomCore => EngineIndex == 3;
    public bool ChooseBuild => EngineIndex is 1 or 2;
    public bool UseDownload => OnlyJava || IncludeJava;
    public bool ShowMcdr => UseMcdr && !OnlyJava;

    private CreateForm? plannedForm;
    private string? installTicket;
    private CreateForm CurrentForm => new(Target.Trim(),
        EngineIndex switch { 1 => "Paper", 2 => "Fabric", 3 => "Custom", 4 => "Java", _ => "Vanilla" },
        OnlineCore ? GameVersion.Trim() : "", ChooseBuild ? BuildNumber.Trim() : "", CustomCore ? CustomJar.Trim() : "",
        int.TryParse(ServerPort, out int port) ? port : 0, int.TryParse(Heap, out int mb) ? mb : 0,
        UseDownload ? "" : NewJava.Trim(), !UseDownload ? 0 : int.TryParse(JavaMajor, out int major) && major > 0
            ? major : OnlineCore && string.IsNullOrWhiteSpace(JavaMajor) ? -1 : 100,
        ShowMcdr ? BasePython.Trim() : "", ShowMcdr ? McdrVersion.Trim() : "", HandlerName.Trim(), ExtraJvm.Trim());

    partial void OnEngineIndexChanged(int value)
    {
        HandlerName = value == 1 ? "bukkit_handler" : "vanilla_handler";
        BuildNumber = "";
        ResetPlan();
    }

    public void ResetPlan()
    {
        Approved = Planned = Eula = false;
        PlanText = InstallStatus = "";
        installTicket = null;
    }

    [RelayCommand]
    private async Task PlanAsync()
    {
        ResetPlan();
        if (ShowMcdr && (string.IsNullOrWhiteSpace(McdrVersion) || string.IsNullOrWhiteSpace(BasePython)))
        {
            InstallStatus = "请填写 Python 路径和 MCDR 版本。";
            return;
        }
        var form = CurrentForm;
        InstallStatus = "正在读取来源和检查运行环境…";
        var result = await CallAsync(new("Plan", Create: form));
        if (form != CurrentForm) { InstallStatus = "输入已更改，请重新预览。"; return; }
        plannedForm = form;
        PlanText = result.Preview ?? "";
        installTicket = result.Ticket;
        Planned = installTicket != null;
        InstallStatus = result.Error ?? "请向下查看安装计划并确认。";
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (installTicket == null || !Approved || plannedForm != CurrentForm)
        {
            ResetPlan();
            InstallStatus = "输入已更改，请重新预览。";
            return;
        }
        if (!OnlyJava && !Eula) { InstallStatus = "请阅读并接受 Minecraft EULA。"; return; }
        Installing = true;
        InstallStatus = "正在提交安装…";
        try
        {
            var task = client.SendAsync(new Request("Create", RequestId: Guid.NewGuid(), Text: installTicket,
                Confirmed: true, AcceptEula: Eula), lifetime.Token);
            while (await Task.WhenAny(task, Task.Delay(750)) != task)
            {
                var update = await CallAsync(new("Progress", Text: installTicket));
                if (update.Preview != null) InstallStatus = update.Preview;
            }
            var result = await task;
            InstallStatus = result.Error ?? result.Preview ?? "";
            if (result.Ticket is { } id)
            {
                var item = Items.FirstOrDefault(c => c.State.Id == id);
                if (item != null) Index = Items.IndexOf(item);
                else pendingSelection = id;
                Importing = false;
                Note(InstallStatus);
            }
        }
        catch (Exception ex) when (IsTransportError(ex))
        { InstallStatus = "连接中断，后台任务可能仍在运行。请核对目录与实例列表。"; }
        finally { Installing = Planned = Approved = Eula = false; installTicket = null; }
    }

    [RelayCommand]
    private async Task AbortAsync()
    {
        if (Installing) await CallAsync(new("Cancel", Text: installTicket));
    }

    [ObservableProperty] private string pluginKey = "";

    [RelayCommand]
    private async Task PluginAsync(string action)
    {
        if (editorId == null || Selected?.State.Id != editorId || !Selected.Active) return;
        var key = PluginKey.Trim();
        if (action != "list" && !System.Text.RegularExpressions.Regex.IsMatch(key, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z"))
        { EditStatus = "请输入单个插件 ID 或文件名。"; return; }
        string command = "!!MCDR plugin " + action + (action == "list" ? "" : " " + key) +
            (action == "install" ? " --dry-run" : "");
        var result = await CallAsync(new("Console", editorId, Guid.NewGuid(), Text: command));
        EditStatus = result.Error ?? $"已发送 {command}，请在控制台核对结果。";
    }

    [ObservableProperty] private string editPath = "config.yml";
    [ObservableProperty] private string editorText = "";
    [ObservableProperty] private string pluginSource = "";
    [ObservableProperty] private string editStatus = "";
    [ObservableProperty] private bool editReady;
    [ObservableProperty] private bool trustChange;
    [ObservableProperty] private bool editing;
    private string? editTicket, originalText, editorId;
    private EditForm? editPlan;
    public void ResetEditor()
    {
        editorId = Selected?.State.Id;
        EditPath = "config.yml";
        PluginKey = PluginSource = EditorText = EditStatus = "";
        EditReady = TrustChange = false;
        editTicket = originalText = null;
        editPlan = null;
    }

    private EditForm EditInput(string action) => new(action, EditPath.Trim(),
        action == "Save" ? EditorText : PluginSource.Trim(), action == "Save" ? originalText : null);

    [RelayCommand]
    private async Task ManageAsync(string action)
    {
        if (editorId == null || editorId != Selected?.State.Id || Editing) return;
        var ticket = editTicket;
        bool approved = TrustChange;
        Editing = true;
        EditReady = TrustChange = false;
        EditStatus = "处理中…";
        try
        {
            if (action is "Read" or "List")
            {
                if (action == "List") EditPath = "";
                var result = await CallAsync(new("InspectMcdr", editorId, Text: action == "List" ? "plugins" : EditPath.Trim()));
                EditorText = result.Preview ?? "";
                originalText = action == "Read" ? result.Preview : null;
                EditStatus = result.Error ?? (action == "List" ? "更新已有插件时填写上方清单中的相对路径，新装留空。" : "编辑后请预览变更。");
            }
            else if (action == "Apply")
            {
                if (!approved || ticket == null || editPlan == null || editPlan != EditInput(editPlan.Action))
                { EditStatus = "内容已更改，请重新预览。"; return; }
                var result = await CallAsync(new("ApplyEdit", editorId, Guid.NewGuid(), Text: ticket, Confirmed: true));
                EditStatus = result.Error ?? result.Preview ?? "";
                originalText = null;
            }
            else
            {
                editPlan = EditInput(action);
                var result = await CallAsync(new("PreviewEdit", editorId, Edit: editPlan));
                EditStatus = result.Error ?? result.Preview ?? "";
                editTicket = result.Ticket;
                EditReady = editTicket != null;
            }
        }
        finally { Editing = false; }
    }
}
