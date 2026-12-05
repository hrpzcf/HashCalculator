using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HashCalculator.Others;
using HashCalculator.ViewModels.Windows;
using HashCalculator.Views.Pages;
using HashCalculator.Views.Windows;
using Microsoft.Win32;
using Wpf.Ui;
using Wpfctrls = Wpf.Ui.Controls;

namespace HashCalculator.ViewModels.Pages;

public class HomeViewModel : BaseViewModel
{
    private readonly Lock displayingModelLock = new Lock();
    private volatile int serial = 0;
    private int pendingModelsCount = 0;
    private object selectedHashVieModel = -1;
    private List<HashViewModel> displayedModels = new List<HashViewModel>();
    private CancellationTokenSource _cancellation = new CancellationTokenSource();
    private CancellationTokenSource searchCancellation = new CancellationTokenSource();
    private NavigationService navigationService = null;
    private string hashCheckReport = string.Empty;
    private string hashValueStringOrChecklistPath = null;
    private JobStatus batchStatus = JobStatus.None;
    private bool isBusy = false;
    private string busyText = string.Empty;

    private RelayCommand mainWindowTopmostCmd;
    private RelayCommand clearAllTableLinesCmd;
    private RelayCommand exportHashResultsCmd;
    private RelayCommand cancelRealtimeExportCmd;
    private RelayCommand copyAndRestartModelsCmd;
    private RelayCommand refreshOriginalModelsCmd;
    private RelayCommand forceRefreshOriginalModelsCmd;
    private RelayCommand selectChecklistFileCmd;
    private RelayCommand startCheckHashResultsCmd;
    private RelayCommand selectFilesToHashCmd;
    private RelayCommand selectFoldersToHashCmd;
    private RelayCommand cancelDisplayedModelsCmd;
    private RelayCommand pauseDisplayedModelsCmd;
    private RelayCommand continueDisplayedModelsCmd;
    private RelayCommand copyFilesNameCmd;
    private RelayCommand copyFilesFullPathCmd;
    private RelayCommand openFolderSelectItemsCmd;
    private RelayCommand openModelsFilePathCmd;
    private RelayCommand openFilesPropertyCmd;
    private RelayCommand deleteSelectedModelsFileCmd;
    private RelayCommand removeSelectedModelsCmd;
    private RelayCommand stopEnumeratingPackageCmd;
    private RelayCommand changeAlgosExportStateCmd;
    private RelayCommand copyFormattedModelsHashCmd;
    private RelayCommand copyFormattedModelsHashesCmd;
    private RelayCommand copyUnformattedModelsHashCmd;
    private RelayCommand copyUnformattedModelsHashesCmd;
    private RelayCommand displayMainWindowButtonsCmd;
    private RelayCommand openFilterOperationWindowCmd;

    private GenericItemModel[] switchAlgoExportStateCmds;
    private GenericItemModel[] ctrlHashViewModelTaskCmds;

    // 注意数组类型和上面不一样，是 GroupedItemModel 非 GenericItemModel
    private GroupedItemModel[] switchDisplayedAlgoCmds;
    private GroupedItemModel[] addTemporaryAlgorithmCmds;

    public HomeViewModel(FilterOperationModel model)
    {
        Current = this;
        this.FilterAndOperationModel = model;
        this.JobScheduler = new JobScheduler(Settings.Current.SelectedTaskNumberLimit);
        this.JobScheduler.JobStatusChanged += status =>
        {
            Synchronization.UI.Invoke(() => { this.BatchStatus = status; });
        };
        this.JobScheduler.PendingCountChanged += count =>
        {
            Synchronization.UI.Invoke(() => { this.PendingModelsCount = count; });
        };
        // 作业结束即写入实时导出结果：写入器内部只挑计算成功的作业，未待命时直接返回
        this.JobScheduler.JobFinished += RealtimeResultWriter.Current.AppendFormattedText;
        // 算法被重新排序后，缓存的分组算法菜单需要重建以跟随新顺序
        AlgorithmsModel.AlgoOrderChanged += this.InvalidateAlgoCmds;
    }

    private void InvalidateAlgoCmds()
    {
        this.switchDisplayedAlgoCmds = null;
        this.addTemporaryAlgorithmCmds = null;
        this.NotifyPropertyChanged(nameof(this.SwitchDisplayedAlgoCmds));
        this.NotifyPropertyChanged(nameof(this.AddTemporaryAlgorithmCmds));
    }

    public static HomeViewModel Current { get; private set; }

    public JobScheduler JobScheduler { get; }

    public FilterOperationWindow FilterWindowInstance { get; private set; }

    public FilterOperationModel FilterAndOperationModel { get; private set; }

    public string Report
    {
        get
        {
            if (string.IsNullOrEmpty(this.hashCheckReport))
            {
                return "暂无校验报告...";
            }
            else
            {
                return this.hashCheckReport;
            }
        }
        set => this.SetPropNotify(ref this.hashCheckReport, value);
    }

    public object SelectedHashVieModel
    {
        get => this.selectedHashVieModel;
        set => this.SetPropNotify(ref this.selectedHashVieModel, value);
    }

    public string HashStringOrChecklistPath
    {
        get => this.hashValueStringOrChecklistPath;
        set => this.SetPropNotify(ref this.hashValueStringOrChecklistPath, value);
    }

    public JobStatus BatchStatus
    {
        get => this.batchStatus;
        set
        {
            if ((this.batchStatus != JobStatus.Started) && value == JobStatus.Started)
            {
                this.Report = string.Empty;
                // 必须在任何作业结束通知之前打开文件，否则首批完成的行会无处可写
                this.StartRealtimeExport();
                this.SetPropNotify(ref this.batchStatus, value);
            }
            else if (this.batchStatus == JobStatus.Started && value == JobStatus.Stopped)
            {
                this.GenerateFileHashCheckReport();
                this.SetPropNotify(ref this.batchStatus, value);
                this.StopRealtimeExport();
            }
        }
    }

    public bool IsBusy
    {
        get => this.isBusy;
        set => this.SetPropNotify(ref this.isBusy, value);
    }

    public string BusyText
    {
        get => this.busyText;
        set => this.SetPropNotify(ref this.busyText, value);
    }

    internal void EnterBusy(string text)
    {
        this.BusyText = text;
        this.IsBusy = true;
    }

    internal void ExitBusy()
    {
        this.IsBusy = false;
        this.BusyText = string.Empty;
    }

    public int PendingModelsCount
    {
        get => this.pendingModelsCount;
        set => this.SetPropNotify(ref this.pendingModelsCount, value);
    }

    private CancellationTokenSource Cancellation
    {
        get => this._cancellation;
        set
        {
            if (value is null)
            {
                this._cancellation = new CancellationTokenSource();
            }
            else
            {
                this._cancellation = value;
            }
        }
    }

    public void SetModelNavigationService(NavigationService service)
    {
        this.navigationService = service;
    }

    /// <summary>
    /// 检查剪贴板字符，在符合要求时把它设置到主窗口的校验信息输入框内
    /// </summary>
    public async Task<HashChecklist> GetClipboardChecklistAsync()
    {
        if (CommonUtils.ClipboardGetText(out string text) &&
            text.Length >= Settings.Current.MinCopiedCharsToTriggerHashCheck &&
            text.Length <= Settings.Current.MaxCopiedCharsToTriggerHashCheck)
        {
            HashChecklist checklist;
            if (File.Exists(text))
            {
                this.EnterBusy("正在打开校验信息文件...");
                try
                {
                    checklist = await Task.Run(() => HashChecklist.File(text));
                }
                finally
                {
                    this.ExitBusy();
                }
            }
            else
            {
                checklist = HashChecklist.Text(text);
            }
            if (checklist.ReasonForFailure == null)
            {
                this.HashStringOrChecklistPath = text;
                return checklist;
            }
        }
        return default(HashChecklist);
    }

    public async void CheckHashUseClipboardText()
    {
        if (HashModelStore.HashViewModels.AnyItem() &&
            (await this.GetClipboardChecklistAsync()) is HashChecklist checklist)
        {
            if (this.BatchStatus != JobStatus.Started &&
                await this.CheckFilesHashBasedOnStringOrChecklistAsync(checklist) &&
                Settings.Current.SwitchMainWndFgWhenNewHashCopied)
            {
                // 先导航回主页，再激活窗口：导航是状态切换，激活是把窗口带到前台。
                // 注意：多实例时各实例都会做此动作（剪贴板校验需在所有实例内尝试），
                // 因此可能出现多个窗口同时尝试抢占前台，此为本功能固有的多实例边界情况。
                MainWindow.Current?.NavigateTo(typeof(HomePage));
                MainWindow.Current?.EnsureWindowIsShownAndActivated();
            }
        }
    }

    private void AddModelToDisplay(HashModelArg arg, CancellationToken token)
    {
        // 若不在此拦截，取消/清空之后仍会有漏网的任务完成
        if (token.IsCancellationRequested)
        {
            return;
        }
        // 实测在 UI 线程构造 Model，添加到列表的速度是最快的
        HashViewModel hashViewModel = new(++this.serial, arg);
        if (Settings.Current.AutomaticallyStartAfterModelAdded)
        {
            this.JobScheduler.Start(hashViewModel, ComputeIntent.FillMissing);
        }
        this.displayedModels.Add(hashViewModel);
        HashModelStore.HashViewModels.Add(hashViewModel);
    }

    private void AddModelsToDisplayList(List<HashModelArg> args, CancellationToken token)
    {
        // 若不在此拦截，取消/清空之后仍会有漏网的任务完成
        if (token.IsCancellationRequested)
        {
            return;
        }
        List<HashViewModel> constructedModels = new();
        foreach (HashModelArg arg in args)
        {
            // 实测在 UI 线程构造 Model，添加到列表的速度是最快的
            HashViewModel hashViewModel = new(++this.serial, arg);
            constructedModels.Add(hashViewModel);
        }
        if (Settings.Current.AutomaticallyStartAfterModelAdded)
        {
            this.JobScheduler.Start(constructedModels, ComputeIntent.FillMissing);
        }
        this.displayedModels.AddRange(constructedModels);
        HashModelStore.HashViewModels.AddItems(constructedModels);
    }

    public async void BeginDisplayModels(IEnumerable<HashViewModel> models)
    {
        CancellationToken token = this.Cancellation.Token;
        await Task.Run(() =>
        {
            lock (this.displayingModelLock)
            {
                int batchSize = Settings.Current.AddHashViewModelsBatchSize;
                if (batchSize <= 1)
                {
                    foreach (HashModelArg arg in models.Select(i => i.Arguments))
                    {
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }
                        arg.PresetAlgos = null;
                        Synchronization.UI.Invoke(() => this.AddModelToDisplay(arg, token),
                            DispatcherPriority.Background);
                    }
                }
                else
                {
                    List<HashModelArg> buffer = new(batchSize);
                    foreach (HashModelArg arg in models.Select(i => i.Arguments))
                    {
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }
                        arg.PresetAlgos = null;
                        buffer.Add(arg);
                        if (buffer.Count >= batchSize)
                        {
                            Synchronization.UI.Invoke(() => this.AddModelsToDisplayList(buffer, token),
                                DispatcherPriority.Background);
                            buffer.Clear();
                        }
                    }
                    if (buffer.Count > 0)
                    {
                        Synchronization.UI.Invoke(() => this.AddModelsToDisplayList(buffer, token),
                            DispatcherPriority.Background);
                    }
                }
            }
        }, token);
    }

    public async void BeginDisplayModels(params PathPackage[] packages)
    {
        CancellationToken token = this.Cancellation.Token;
        await Task.Run(() =>
        {
            CancellationToken stopSearchingToken = this.searchCancellation.Token;
            lock (this.displayingModelLock)
            {
                int batchSize = Settings.Current.AddHashViewModelsBatchSize;
                if (batchSize <= 1)
                {
                    foreach (PathPackage package in packages)
                    {
                        if (token.IsCancellationRequested ||
                            stopSearchingToken.IsCancellationRequested)
                        {
                            break;
                        }
                        package.StopSearchingToken = stopSearchingToken;
                        foreach (HashModelArg arg in package)
                        {
                            if (token.IsCancellationRequested)
                            {
                                break;
                            }
                            Synchronization.UI.Invoke(() => this.AddModelToDisplay(arg, token),
                                DispatcherPriority.Background);
                        }
                    }
                }
                else
                {
                    List<HashModelArg> buffer = new(batchSize);
                    foreach (PathPackage package in packages)
                    {
                        if (token.IsCancellationRequested ||
                            stopSearchingToken.IsCancellationRequested)
                        {
                            break;
                        }
                        package.StopSearchingToken = stopSearchingToken;
                        foreach (HashModelArg arg in package)
                        {
                            if (token.IsCancellationRequested)
                            {
                                break;
                            }
                            buffer.Add(arg);
                            if (buffer.Count >= batchSize)
                            {
                                Synchronization.UI.Invoke(() => this.AddModelsToDisplayList(buffer, token),
                                    DispatcherPriority.Background);
                                buffer.Clear();
                            }
                        }
                    }
                    if (buffer.Count > 0)
                    {
                        Synchronization.UI.Invoke(() => this.AddModelsToDisplayList(buffer, token),
                            DispatcherPriority.Background);
                    }
                }
            }
        }, token);
    }

    public void GenerateFileHashCheckReport()
    {
        if (Settings.Current.ClearSelectedItemsAfterCompletion)
        {
            this.SelectedHashVieModel = null;
        }
        int noresult, unrelated, matched, mismatch,
            uncertain, succeeded, canceled, hasFailed, totalHash;
        noresult = unrelated = matched = mismatch =
            uncertain = succeeded = canceled = hasFailed = totalHash = 0;
        Dictionary<byte[], List<HashViewModel>> hashViewModels =
            new Dictionary<byte[], List<HashViewModel>>(BytesComparer.Default);
        foreach (HashViewModel hm in HashModelStore.HashViewModels)
        {
            hm.HashColorID = null;
            switch (hm.Result)
            {
                case HashResult.Canceled:
                    ++canceled;
                    break;
                case HashResult.Failed:
                    ++hasFailed;
                    break;
                case HashResult.Succeeded:
                    ++succeeded;
                    if (Settings.Current.MarkTheSameHashValues)
                    {
                        byte[] key = hm.CurrentInOutModel.HashResult;
                        if (!hashViewModels.TryGetValue(key, out List<HashViewModel> value))
                        {
                            value = new List<HashViewModel>();
                            hashViewModels[key] = value;
                        }
                        value.Add(hm);
                    }
                    break;
            }
            if (hm.AlgoInOutModels != null)
            {
                foreach (AlgoInOutModel model in hm.AlgoInOutModels)
                {
                    ++totalHash;
                    switch (model.HashCmpResult)
                    {
                        case CmpRes.NoResult:
                            ++noresult;
                            break;
                        case CmpRes.Unrelated:
                            ++unrelated;
                            break;
                        case CmpRes.Matched:
                            ++matched;
                            break;
                        case CmpRes.Mismatch:
                            ++mismatch;
                            break;
                        case CmpRes.Uncertain:
                            ++uncertain;
                            break;
                    }
                }
            }
        }
        StringBuilder builder = new StringBuilder();
        builder.Append($"总行数：{HashModelStore.HashViewModels.Count}\n已成功：{succeeded}\n");
        builder.Append($"已失败：{hasFailed}\n已取消：{canceled}\n\n");
        builder.Append($"校验汇总：\n算法数：{totalHash}\n");
        builder.Append($"已匹配：{matched}\n不匹配：{mismatch}\n");
        builder.Append($"不确定：{uncertain}\n无关联：{unrelated}\n未校验：{noresult}");
        this.Report = builder.ToString();
        if (Settings.Current.MarkTheSameHashValues)
        {
            KeyValuePair<byte[], List<HashViewModel>>[] finalModels = hashViewModels.Where(
                i => i.Value.Count > 1).ToArray();
            IEnumerable<ComparableColor> colors = CommonUtils.ColorGenerator(
                finalModels.Length,
                Settings.Current.LuminanceOfTableRowsWithSameHash,
                Settings.Current.SaturationOfTableRowsWithSameHash).Select(i => new ComparableColor(i));
            foreach (Tuple<KeyValuePair<byte[], List<HashViewModel>>, ComparableColor> tuple in finalModels.ZipElements(colors))
            {
                foreach (HashViewModel hashViewModel in tuple.Item1.Value)
                {
                    hashViewModel.HashColorID = tuple.Item2;
                }
            }
        }
    }

    private void CopyFilesNameOrPathAction(object param, bool copyName)
    {
        if (param is IList selectedModels)
        {
            int count = selectedModels.Count;
            if (count == 0)
            {
                return;
            }
            bool fullPathCopied = false;
            StringBuilder stringBuilder = new StringBuilder();
            for (int i = 0; i < count; ++i)
            {
                HashViewModel model = (HashViewModel)selectedModels[i];
                if (i != 0)
                {
                    stringBuilder.AppendLine();
                }
                if (copyName)
                {
                    stringBuilder.Append(model.Information.Name);
                }
                else if (!model.Arguments.Deprecated)
                {
                    fullPathCopied = true;
                    stringBuilder.Append(model.Information.FullName);
                }
            }
            if (stringBuilder.Length != 0)
            {
                CommonUtils.ClipboardSetText(stringBuilder.ToString());
                NotificationSender.SnackbarSuccess("已复制文件名或文件路径到剪贴板。");
            }
            if (!copyName && !fullPathCopied)
            {
                NotificationSender.SnackbarWarning("文件不存在所以完整路径没有被复制。");
            }
        }
    }

    private void CopyFilesNameAction(object param)
    {
        this.CopyFilesNameOrPathAction(param, true);
    }

    public ICommand CopyFilesNameCmd
    {
        get
        {
            this.copyFilesNameCmd ??= new RelayCommand(this.CopyFilesNameAction);
            return this.copyFilesNameCmd;
        }
    }

    private void CopyFilesPathAction(object param)
    {
        this.CopyFilesNameOrPathAction(param, false);
    }

    public ICommand CopyFilesFullPathCmd
    {
        get
        {
            this.copyFilesFullPathCmd ??= new RelayCommand(this.CopyFilesPathAction);
            return this.copyFilesFullPathCmd;
        }
    }

    private void CopyFormattedModelsHashAction(object param, OutputType outputType, bool copyAll)
    {
        if (param is IList selectedModels && selectedModels.AnyItem())
        {
            StringBuilder stringBuilder = new StringBuilder();
            string format = Settings.Current.GenerateTextInFormat ?
                Settings.Current.FormatForGenerateText : null;
            foreach (HashViewModel model in selectedModels)
            {
                if (model.GenerateTextInFormat(format, outputType, copyAll, endLine: true, seeExport: false,
                    Settings.Current.CaseOfCopiedAlgNameFollowsOutputType) is string text)
                {
                    stringBuilder.Append(text);
                }
            }
            if (stringBuilder.Length > 0)
            {
                stringBuilder.Remove(stringBuilder.Length - 1, 1);
                CommonUtils.ClipboardSetText(stringBuilder.ToString());
                NotificationSender.SnackbarSuccess($"已按模板复制所选行的当前结果或全部结果");
            }
        }
    }

    public ICommand CopyFormattedModelsHashCmd
    {
        get
        {
            this.copyFormattedModelsHashCmd ??= new RelayCommand(
                param => this.CopyFormattedModelsHashAction(param, OutputType.Unknown, false));
            return this.copyFormattedModelsHashCmd;
        }
    }

    public ICommand CopyFormattedModelsHashesCmd
    {
        get
        {
            this.copyFormattedModelsHashesCmd ??= new RelayCommand(
                param => this.CopyFormattedModelsHashAction(param, OutputType.Unknown, true));
            return this.copyFormattedModelsHashesCmd;
        }
    }

    private void CopyUnformattedModelsHashAction(object param, OutputType outputType, bool copyAll)
    {
        if (param is IList selectedModels && selectedModels.AnyItem())
        {
            StringBuilder stringBuilder = new StringBuilder();
            foreach (HashViewModel model in selectedModels)
            {
                if (model.GenerateTextInFormat(null, outputType, copyAll, endLine: true, seeExport: false,
                    casedName: false) is string text)
                {
                    stringBuilder.Append(text);
                }
            }
            if (stringBuilder.Length > 0)
            {
                stringBuilder.Remove(stringBuilder.Length - 1, 1);
                CommonUtils.ClipboardSetText(stringBuilder.ToString());
                NotificationSender.SnackbarSuccess("已复制所选行的当前哈希值或全部哈希值");
            }
        }
    }

    public ICommand CopyUnformattedModelsHashCmd
    {
        get
        {
            this.copyUnformattedModelsHashCmd ??= new RelayCommand(
                param => this.CopyUnformattedModelsHashAction(param, OutputType.Unknown, copyAll: false));
            return this.copyUnformattedModelsHashCmd;
        }
    }

    public ICommand CopyUnformattedModelsHashesCmd
    {
        get
        {
            this.copyUnformattedModelsHashesCmd ??= new RelayCommand(
                param => this.CopyUnformattedModelsHashAction(param, OutputType.Unknown, copyAll: true));
            return this.copyUnformattedModelsHashesCmd;
        }
    }

    private void OpenFolderSelectItemsAction(object param)
    {
        if (param is IList selectedModels && selectedModels.AnyItem())
        {
            Dictionary<string, List<string>> groupByDir =
                new Dictionary<string, List<string>>();
            foreach (HashViewModel model in selectedModels)
            {
                bool isMatched = false;
                if (!Path.IsPathRooted(model.Arguments.FilePath))
                {
                    continue;
                }
                foreach (string key in groupByDir.Keys)
                {
                    if (model.Information.ParentSameWith(key))
                    {
                        isMatched = true;
                        groupByDir[key].Add(model.Information.Name);
                        break;
                    }
                }
                if (!isMatched)
                {
                    groupByDir[model.Information.DirectoryName] = new List<string> {
                        model.Information.Name };
                }
            }
            if (groupByDir.Count != 0)
            {
                foreach (string folderFullPath in groupByDir.Keys)
                {
                    CommonUtils.OpenFolderAndSelectItems(
                        folderFullPath, groupByDir[folderFullPath]);
                }
            }
        }
    }

    public ICommand OpenFolderSelectItemsCmd
    {
        get
        {
            this.openFolderSelectItemsCmd ??= new RelayCommand(this.OpenFolderSelectItemsAction);
            return this.openFolderSelectItemsCmd;
        }
    }

    private void OpenModelsFilePathAction(object param)
    {
        if (param is IList selectedModels)
        {
            int count = selectedModels.Count;
            for (int i = 0; i < count; ++i)
            {
                HashViewModel model = (HashViewModel)selectedModels[i];
                if (!File.Exists(model.Information.FullName))
                {
                    continue;
                }
                SHELL32.ShellExecuteW(MainWindow.WndHandle, "open",
                    model.Information.FullName, null,
                    Path.GetDirectoryName(model.Information.FullName), ShowCmd.SW_SHOWNORMAL);
            }
        }
    }

    public ICommand OpenModelsFilePathCmd
    {
        get
        {
            this.openModelsFilePathCmd ??= new RelayCommand(this.OpenModelsFilePathAction);
            return this.openModelsFilePathCmd;
        }
    }

    private void OpenFilesPropertyAction(object param)
    {
        if (param is IList selectedModels)
        {
            int count = selectedModels.Count;
            for (int i = 0; i < count; ++i)
            {
                HashViewModel model = (HashViewModel)selectedModels[i];
                if (File.Exists(model.Information.FullName))
                {
                    SHELLEXECUTEINFOW shellExecuteInfo = new SHELLEXECUTEINFOW();
                    shellExecuteInfo.cbSize = Marshal.SizeOf(shellExecuteInfo);
                    shellExecuteInfo.fMask = SEMaskFlags.SEE_MASK_INVOKEIDLIST;
                    shellExecuteInfo.hwnd = MainWindow.WndHandle;
                    shellExecuteInfo.lpVerb = "properties";
                    shellExecuteInfo.lpFile = model.Information.FullName;
                    shellExecuteInfo.lpDirectory = model.Information.DirectoryName;
                    shellExecuteInfo.nShow = ShowCmd.SW_SHOWNORMAL;
                    SHELL32.ShellExecuteExW(ref shellExecuteInfo);
                }
            }
        }
    }

    public ICommand OpenFilesPropertyCmd
    {
        get
        {
            this.openFilesPropertyCmd ??= new RelayCommand(this.OpenFilesPropertyAction);
            return this.openFilesPropertyCmd;
        }
    }

    private void DisplayMainWindowButtonsAction(object param)
    {
        Settings.Current.DisplayMainWindowButtons = true;
    }

    public ICommand DisplayMainWindowButtonsCmd
    {
        get
        {
            this.displayMainWindowButtonsCmd ??= new RelayCommand(this.DisplayMainWindowButtonsAction);
            return this.displayMainWindowButtonsCmd;
        }
    }

    private void OpenFilterOperationWindowAction(object param)
    {
        if (this.FilterWindowInstance is null)
        {
            this.FilterWindowInstance = App.GetRequiredService<FilterOperationWindow>();
            this.FilterWindowInstance.Closed += (s, e) => { this.FilterWindowInstance = null; };
            this.FilterWindowInstance.Show();
        }
        else
        {
            if (this.FilterWindowInstance.WindowState != WindowState.Normal)
            {
                this.FilterWindowInstance.WindowState = WindowState.Normal;
            }
            if (!this.FilterWindowInstance.IsActive)
            {
                this.FilterWindowInstance.Activate();
            }
        }
    }

    public ICommand OpenFilterOperationWindowCmd
    {
        get
        {
            this.openFilterOperationWindowCmd ??= new RelayCommand(this.OpenFilterOperationWindowAction);
            return this.openFilterOperationWindowCmd;
        }
    }

    public void RefreshAllOutputTypeAction()
    {
        foreach (HashViewModel model in HashModelStore.HashViewModels)
        {
            if (model.HasBeenRun)
            {
                model.SelectedOutputType = Settings.Current.SelectedOutputType;
            }
        }
    }

    private async void DeleteSelectedModelsFileAction(object param)
    {
        if (param is IList selectedModels)
        {
            int count = selectedModels.Count;
            if (count == 0)
            {
                return;
            }
            string deleteFileTip;
            if (Settings.Current.PermanentlyDeleteFiles)
            {
                deleteFileTip = $"确定永久删除选中的 {count} 个文件吗？";
            }
            else
            {
                deleteFileTip = $"确定把选中的 {count} 个文件移动到回收站吗？";
            }
            if (NotificationSender.ShowMessageBox(
                MainWindow.Current,
                "提示",
                deleteFileTip,
                closeButtonText: "否",
                primaryButtonText: "是") != Wpfctrls.ContentDialogResult.Primary)
            {
                return;
            }
            ProgressWindowModel progress = new ProgressWindowModel()
            {
                IsCancelled = true,
                TotalCount = count,
                SubProgressVisibility = Visibility.Collapsed,
                TotalProgressVisibility = Visibility.Collapsed,
                WindowTitle = "正在删除...",
                TotalString = "文件数量多的情况下耗时较长，请耐心等候...",
            };
            ProgressWindow progressWindow = new ProgressWindow(progress)
            {
                Owner = MainWindow.Current,
            };
            HashViewModel[] targets = selectedModels.Cast<HashViewModel>().ToArray();
            this.JobScheduler.Cancel(targets);
            HashModelStore.HashViewModels.RemoveItems(targets);
            Task<string> deleteFileTask = Task.Run(() =>
            {
                try
                {
                    if (Settings.Current.PermanentlyDeleteFiles)
                    {
                        List<string> fileNameList = new List<string>();
                        foreach (HashViewModel model in targets)
                        {
                            try
                            {
                                model.Information.Delete();
                            }
                            catch (Exception)
                            {
                                fileNameList.Add(model.FileName);
                            }
                        }
                        if (fileNameList.Count != 0)
                        {
                            return "以下文件删除失败：\n" + '\n'.Join(fileNameList);
                        }
                        return default(string);
                    }
                    else
                    {
                        string allInOneStr = '\0'.Join(targets.Select(i => i.Information.FullName));
                        if (!CommonUtils.SendToRecycleBin(MainWindow.WndHandle,
                            allInOneStr, Settings.Current.MoveFilesToRecycleBinSilently))
                        {
                            return "移动文件到回收站失败，可能部分文件未移动！";
                        }
                        return default(string);
                    }
                }
                catch (Exception ex)
                {
                    return $"删除文件或移动文件到回收站的过程出现异常：{ex.Message}";
                }
                finally
                {
                    progress.AutoClose = true;
                    Synchronization.UI.Invoke(() => { progressWindow.DialogResult = false; });
                }
            });
            progressWindow.ShowDialog();
            string exceptionMessage = await deleteFileTask;
            if (!string.IsNullOrEmpty(exceptionMessage))
            {
                NotificationSender.ShowMessageBox(MainWindow.Current, "错误", exceptionMessage);
            }
            this.GenerateFileHashCheckReport();
        }
    }

    public ICommand DeleteSelectedModelsFileCmd
    {
        get
        {
            this.deleteSelectedModelsFileCmd ??= new RelayCommand(this.DeleteSelectedModelsFileAction);
            return this.deleteSelectedModelsFileCmd;
        }
    }

    private void RemoveSelectedModelsAction(object param)
    {
        if (param is IList selectedModels)
        {
            HashViewModel[] models = selectedModels.Cast<HashViewModel>().ToArray();
            this.JobScheduler.Cancel(models);
            foreach (HashViewModel model in models)
            {
                this.displayedModels.Remove(model);
            }
            HashModelStore.HashViewModels.RemoveItems(models);
            this.GenerateFileHashCheckReport();
        }
    }

    public ICommand RemoveSelectedModelsCmd
    {
        get
        {
            this.removeSelectedModelsCmd ??= new RelayCommand(this.RemoveSelectedModelsAction);
            return this.removeSelectedModelsCmd;
        }
    }

    private void MainWindowTopmostAction(object param)
    {
        Settings.Current.MainWndTopmost = !Settings.Current.MainWndTopmost;
    }

    public ICommand MainWindowTopmostCmd
    {
        get
        {
            this.mainWindowTopmostCmd ??= new RelayCommand(this.MainWindowTopmostAction);
            return this.mainWindowTopmostCmd;
        }
    }

    public void ClearAllTableLinesAction(object param)
    {
        this.CancelDisplayedModelsAction(null);
        this.serial = 0;
        this.displayedModels.Clear();
        HashModelStore.HashViewModels.Clear();
        // 清空列表不做"遗留"：实时导出的待命状态一并清除；已写入的文件由本轮收尾关闭，不删除
        Settings.Current.ClearRealtimeExport();
    }

    public ICommand ClearAllTableLinesCmd
    {
        get
        {
            this.clearAllTableLinesCmd ??= new RelayCommand(this.ClearAllTableLinesAction);
            return this.clearAllTableLinesCmd;
        }
    }

    private async void ExporHashResultAction(object param)
    {
        if (this.IsBusy)
        {
            return;
        }
        // 点击本按钮一律先清掉实时导出的待命状态：是否重新待命只由下面的分支决定，
        // 避免"设过实时导出却没用上"的状态被遗留到下一轮
        Settings.Current.ClearRealtimeExport();
        if (HashModelStore.HashViewModels.Count == 0)
        {
            try
            {
                this.ArmRealtimeExport();
            }
            catch (Exception ex)
            {
                NotificationSender.SnackbarError($"预约实时导出失败：{ex.Message}");
            }
            return;
        }
        if (!HashModelStore.HashViewModels.Any(i => i.Result == HashResult.Succeeded))
        {
            NotificationSender.SnackbarSecondary("主页列表中没有可以导出的结果。");
            return;
        }
        try
        {
            if (!this.TryChooseExportTarget(out string file, out TemplateForExportModel model))
            {
                return;
            }
            this.EnterBusy("正在导出...");
            try
            {
                OutputType output = OutputType.Unknown;
                if (Settings.Current.UseDefaultOutputTypeWhenExporting)
                {
                    output = Settings.Current.SelectedOutputType;
                }
                bool all = Settings.Current.HowToExportHashValues != ExportAlgo.Current;
                Encoding encoding = model.GetEncoding();
                if (Settings.Current.EachAlgoExportedToSeparateFile)
                {
                    await this.EachAlgoExportedToSeparateFile(file, encoding, model.Template, output);
                }
                else
                {
                    await this.AlgorithmResultsExportedToSameFile(file, encoding, model.Template, output, all);
                }
            }
            finally
            {
                this.ExitBusy();
            }
        }
        catch (Exception ex)
        {
            NotificationSender.SnackbarError($"导出哈希值失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 弹出现有的导出参数窗口与另存为对话框，成功时返回选中的文件与方案。<br/>
    /// 手动导出与实时导出共用本方法，保证两者的参数选择流程完全一致。
    /// </summary>
    /// <param name="file">用户确认的目标文件完整路径。</param>
    /// <param name="model">用户选中的导出方案。</param>
    private bool TryChooseExportTarget(out string file, out TemplateForExportModel model)
    {
        file = null;
        model = null;
        if (!(Settings.Current.TemplatesForExport?.Count > 0))
        {
            NotificationSender.SnackbarWarning("没有可用的导出方案，请到〈导出行为〉中添加。");
            return false;
        }
        if (Settings.Current.AskUserHowToExportResultsEveryTime)
        {
            HowToExportResults howToExportResults = new HowToExportResults()
            {
                Owner = MainWindow.Current,
            };
            if (howToExportResults.ShowDialog() != true)
            {
                return false;
            }
        }
        List<TemplateForExportModel> usingTemplates = new List<TemplateForExportModel>();
        StringBuilder filterStringBuilder = new StringBuilder();
        foreach (TemplateForExportModel template in Settings.Current.TemplatesForExport)
        {
            if (template.GetFilterFormat(Settings.Current.EachAlgoExportedToSeparateFile)
                is string filterFormat)
            {
                usingTemplates.Add(template);
                filterStringBuilder.Append(filterFormat);
                filterStringBuilder.Append('|');
            }
        }
        if (filterStringBuilder.Length > 0)
        {
            filterStringBuilder.Remove(filterStringBuilder.Length - 1, 1);
        }
        if (usingTemplates.Count == 0)
        {
            NotificationSender.SnackbarWarning(
                "没有可用方案，可能方案的扩展名中存在不能用作文件名的字符，请到〈导出行为〉中修改。");
            return false;
        }
        string presetName = Settings.Current.LastSavedName;
        string defaultNoExt = "hashsums";
        string nameNoExt = string.IsNullOrEmpty(presetName) ? defaultNoExt :
            Path.GetFileNameWithoutExtension(presetName);
        if (string.IsNullOrEmpty(nameNoExt))
        {
            nameNoExt = defaultNoExt;
        }
        presetName = Settings.Current.EachAlgoExportedToSeparateFile ? nameNoExt :
            $"{nameNoExt}{usingTemplates[0].Extension}";
        SaveFileDialog saveFileDialog = new SaveFileDialog()
        {
            ValidateNames = true,
            Filter = filterStringBuilder.ToString(),
            FileName = presetName,
            InitialDirectory = Settings.Current.LastUsedPath,
        };
        if (saveFileDialog.ShowDialog() != true)
        {
            return false;
        }
        Settings.Current.LastSavedName = Path.GetFileName(saveFileDialog.FileName);
        Settings.Current.LastUsedPath = Path.GetDirectoryName(saveFileDialog.FileName);
        file = saveFileDialog.FileName;
        model = usingTemplates.ElementAt(saveFileDialog.FilterIndex - 1);
        return true;
    }

    /// <summary>
    /// 设置实时导出：沿用现有的导出参数流程选定目标文件，记下模板与编码后进入待命状态。<br/>
    /// 待命状态只服务紧随其后的那一轮计算，结束后即清除。
    /// </summary>
    private void ArmRealtimeExport()
    {
        if (this.TryChooseExportTarget(out string file, out TemplateForExportModel model))
        {
            Settings.Current.RealtimeExportFilePath = file;
            Settings.Current.RealtimeExportTemplate = model.Template;
            Settings.Current.RealtimeExportEncoding = model.UsingEncoding;
            Settings.Current.IsRealtimeExportArmed = true;
            NotificationSender.SnackbarSuccess($"已预约实时导出：下一轮每行完成计算将立即导出结果到 {file}。");
        }
    }

    private void CancelRealtimeExportAction(object param)
    {
        if (Settings.Current.IsRealtimeExportArmed)
        {
            Settings.Current.ClearRealtimeExport();
            NotificationSender.SnackbarSecondary("已取消预约实时导出，下一轮每行完成计算不会立即导出结果。");
        }
    }

    /// <summary>
    /// 取消实时导出的待命状态，已写入的内容不受影响。
    /// </summary>
    public ICommand CancelRealtimeExportCmd
    {
        get
        {
            this.cancelRealtimeExportCmd ??= new RelayCommand(this.CancelRealtimeExportAction);
            return this.cancelRealtimeExportCmd;
        }
    }

    /// <summary>
    /// 本轮计算开始：待命则打开实时导出文件。待命标记要保留到本轮结束，<br/>
    /// 以便计算期间红点仍表示"正在实时导出"；仅当打不开文件时本轮才算作废。
    /// </summary>
    private void StartRealtimeExport()
    {
        if (!Settings.Current.IsRealtimeExportArmed)
        {
            return;
        }
        string filePath = Settings.Current.RealtimeExportFilePath;
        string template = Settings.Current.RealtimeExportTemplate;
        Encoding encoding = TemplateForExportModel.GetEncoding(Settings.Current.RealtimeExportEncoding);
        if (string.IsNullOrEmpty(filePath) ||
            !RealtimeResultWriter.Current.Begin(filePath, template, encoding))
        {
            // 打不开文件本轮就作废，待命标记立即撤掉（失败原因已由写入器提示）
            Settings.Current.ClearRealtimeExport();
        }
    }

    /// <summary>
    /// 本轮计算结束（算完、全部取消或清空列表打断）：关闭实时导出文件、清除待命标记并提示本轮成果。
    /// </summary>
    private void StopRealtimeExport()
    {
        bool wasWriting = RealtimeResultWriter.Current.End(out string filePath, out int fileCount);
        // 无论本轮是否真的写出过内容，待命标记都在此归零，不会遗留到下一轮
        Settings.Current.ClearRealtimeExport();
        if (!wasWriting)
        {
            // 本轮没有打开过写入对象，打开失败时已经在写入器内提示过
            return;
        }
        if (fileCount > 0)
        {
            NotificationSender.SnackbarSuccess($"已实时保存 {fileCount} 个文件的哈希结果到：{filePath}");
        }
        else
        {
            NotificationSender.SnackbarSecondary("本轮没有可实时保存的哈希结果。");
        }
    }

    private async Task EachAlgoExportedToSeparateFile(string file, Encoding encoding,
        string format, OutputType output)
    {
        Dictionary<AlgoType, string> algoTypes = new Dictionary<AlgoType, string>();
        List<HashViewModel> validHashViews = new List<HashViewModel>();
        foreach (HashViewModel hashView in HashModelStore.HashViewModels)
        {
            if (hashView.Result == HashResult.Succeeded &&
                hashView.AlgoInOutModels != null)
            {
                foreach (AlgoInOutModel inOutModel in hashView.AlgoInOutModels)
                {
                    if (!algoTypes.ContainsKey(inOutModel.AlgoType))
                    {
                        string fileFullPath = Path.ChangeExtension(file,
                            inOutModel.AlgoName.ToLower());
                        algoTypes.Add(inOutModel.AlgoType, fileFullPath);
                    }
                }
                validHashViews.Add(hashView);
            }
        }
        List<string> existedFiles = new List<string>();
        foreach (string filePath in algoTypes.Values)
        {
            if (File.Exists(filePath))
            {
                existedFiles.Add(filePath);
            }
        }
        if (existedFiles.Count != 0)
        {
            string paths = '\n'.Join(existedFiles);
            if (NotificationSender.ShowMessageBox(MainWindow.Current,
                "警告", $"已存在以下文件，继续导出将会覆盖原文件，仍然要导出吗？\n{paths}",
                closeButtonText: "否", primaryButtonText: "是")
                != Wpfctrls.ContentDialogResult.Primary)
            {
                return;
            }
        }
        HashSet<AlgoType> algoTypesSet = algoTypes.Keys.ToHashSet();
        foreach (HashViewModel hashView in validHashViews)
        {
            HashSet<AlgoType> typesSet = hashView.AlgoInOutModels.Select(
                i => i.AlgoType).ToHashSet();
            if (!algoTypesSet.SetEquals(typesSet))
            {
                if (NotificationSender.ShowMessageBox(MainWindow.Current,
                    "警告",
                    "并非所有行包含的算法都一样，如果仍要导出结果，则导出的每个清单里包含的文件数量不一样，" +
                        "仍然要导出吗？",
                    closeButtonText: "否", primaryButtonText: "是")
                    == Wpfctrls.ContentDialogResult.Primary)
                {
                    break;
                }
                else
                {
                    return;
                }
            }
        }
        int lineIndex = 0;
        foreach (KeyValuePair<AlgoType, string> keyValuePair in algoTypes)
        {
            using (FileStream fileStream = File.Create(keyValuePair.Value))
            using (StreamWriter streamWriter = new StreamWriter(fileStream, encoding))
            {
                foreach (HashViewModel hashView in validHashViews)
                {
                    foreach (AlgoInOutModel inOutModel in hashView.AlgoInOutModels)
                    {
                        if (inOutModel.AlgoType == keyValuePair.Key)
                        {
                            if (inOutModel.GenerateTextInFormat(hashView, format, output, endLine: true,
                            seeExport: true, casedAlgName: false) is string text)
                            {
                                streamWriter.Write(text);
                            }
                            break;
                        }
                    }
                    // 逐行写出并周期性让出 UI 线程，保证遮罩的转圈动画能刷新
                    if ((lineIndex++ & 0x3F) == 0x3F)
                    {
                        await Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }
            }
        }
    }

    private async Task AlgorithmResultsExportedToSameFile(string file, Encoding encoding,
        string format, OutputType output, bool all)
    {
        using (FileStream fileStream = File.Create(file))
        using (StreamWriter streamWriter = new StreamWriter(fileStream, encoding))
        {
            int lineIndex = 0;
            foreach (HashViewModel hm in HashModelStore.HashViewModels
                .Where(i => i.Result == HashResult.Succeeded))
            {
                if (hm.GenerateTextInFormat(format, output, all, endLine: true, seeExport: true,
                    casedName: false) is string text)
                {
                    streamWriter.Write(text);
                }
                // 逐行写出并周期性让出 UI 线程，保证遮罩的转圈动画能刷新
                if ((lineIndex++ & 0x3F) == 0x3F)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }
        }
    }

    public ICommand ExportHashResultsCmd
    {
        get
        {
            this.exportHashResultsCmd ??= new RelayCommand(this.ExporHashResultAction);
            return this.exportHashResultsCmd;
        }
    }

    public void StartModels(bool newLines, bool force)
    {
        if (!newLines)
        {
            this.JobScheduler.Start(HashModelStore.HashViewModels,
                force ? ComputeIntent.Recompute : ComputeIntent.FillMissing);
        }
        else if (this.displayedModels.Count != 0)
        {
            List<HashViewModel> args = this.displayedModels;
            this.displayedModels = new List<HashViewModel>();
            this.BeginDisplayModels(args);
        }
    }

    private void CopyAndRestartModelsAction(object param)
    {
        this.StartModels(newLines: true, force: false);
    }

    public ICommand CopyAndRestartModelsCmd
    {
        get
        {
            this.copyAndRestartModelsCmd ??= new RelayCommand(this.CopyAndRestartModelsAction);
            return this.copyAndRestartModelsCmd;
        }
    }

    private void RefreshOriginalModelsAction(object param)
    {
        this.StartModels(newLines: false, force: false);
    }

    public ICommand RefreshOriginalModelsCmd
    {
        get
        {
            this.refreshOriginalModelsCmd ??= new RelayCommand(this.RefreshOriginalModelsAction);
            return this.refreshOriginalModelsCmd;
        }
    }

    private void ForceRefreshOriginalModelsAction(object param)
    {
        this.StartModels(newLines: false, force: true);
    }

    public ICommand ForceRefreshOriginalModelsCmd
    {
        get
        {
            this.forceRefreshOriginalModelsCmd ??= new RelayCommand(this.ForceRefreshOriginalModelsAction);
            return this.forceRefreshOriginalModelsCmd;
        }
    }

    private void GenerateOriginFileHashCheckReport()
    {
        foreach (HashViewModel hm in HashModelStore.HashViewModels)
        {
            if (hm.AlgoInOutModels != null)
            {
                foreach (AlgoInOutModel model in hm.AlgoInOutModels)
                {
                    model.HashCmpResult = CmpRes.NoResult;
                }
            }
        }
        this.GenerateFileHashCheckReport();
    }

    public async Task<bool> CheckFilesHashBasedOnStringOrChecklistAsync(HashChecklist checklist)
    {
        if (this.IsBusy)
        {
            return false;
        }
        HashChecklist localChecklist;
        if (checklist == null)
        {
            if (string.IsNullOrEmpty(this.HashStringOrChecklistPath))
            {
                this.GenerateOriginFileHashCheckReport();
                NotificationSender.SnackbarWarning("校验信息输入框没有任何内容！");
                return false;
            }
            string path = this.HashStringOrChecklistPath;
            // HashStringOrChecklistPath 不是一个文件
            if (!File.Exists(path))
            {
                this.EnterBusy("正在校验...");
                try
                {
                    localChecklist = await Task.Run(() => HashChecklist.Text(path));
                }
                finally
                {
                    this.ExitBusy();
                }
            }
            // HashStringOrChecklistPath 是一个文件，但哈希结果列表不是空
            else if (HashModelStore.HashViewModels.Count != 0)
            {
                this.EnterBusy("正在打开校验信息文件...");
                try
                {
                    localChecklist = await Task.Run(() => HashChecklist.File(path));
                    try
                    {
                        string parent = Path.GetDirectoryName(path);
                        // TODO: 统一 AssertRelativeGetFull 方法的调用方式
                        // 目前的情况是在此处有调用，在 PathPackage 内也有调用
                        await Task.Run(() => localChecklist.AssertRelativeGetFull(parent, out _));
                    }
                    catch (Exception)
                    {
                        NotificationSender.SnackbarWarning("无法获取校验信息文件的目录信息。");
                        return false;
                    }
                }
                finally
                {
                    this.ExitBusy();
                }
            }
            // HashStringOrChecklistPath 是一个文件，且哈希结果列表也是空
            else
            {
                this.EnterBusy("正在打开校验信息文件...");
                try
                {
                    HashChecklist newChecklist = await Task.Run(() => HashChecklist.File(path));
                    if (newChecklist.ReasonForFailure != null)
                    {
                        NotificationSender.SnackbarError(newChecklist.ReasonForFailure);
                    }
                    else
                    {
                        // 这里添加要计算哈希值的文件时，看作以多选文件的方式添，所以
                        // PathPackage 的 parent 参数应是 HashStringOrChecklistPath 所在目录
                        string checklistDir = Path.GetDirectoryName(path);
                        this.BeginDisplayModels(new PathPackage(checklistDir, checklistDir, newChecklist,
                            Settings.Current.SelectedSearchMethodForChecklist));
                    }
                    return newChecklist.ReasonForFailure == null;
                }
                finally
                {
                    this.ExitBusy();
                }
            }
        }
        else
        {
            localChecklist = checklist;
        }
        if (localChecklist.ReasonForFailure == null)
        {
            this.EnterBusy("正在校验...");
            try
            {
                HashViewModel[] models = HashModelStore.HashViewModels.ToArray();
                for (int i = 0; i < models.Length; ++i)
                {
                    models[i].ApplyHashCmpResult(localChecklist);
                    // 逐行应用比对结果并周期性让出 UI 线程，保证遮罩的转圈动画能刷新
                    if ((i & 0x3F) == 0x3F)
                    {
                        await Dispatcher.Yield(DispatcherPriority.Background);
                    }
                }
                this.GenerateFileHashCheckReport();
            }
            finally
            {
                this.ExitBusy();
            }
        }
        else
        {
            this.GenerateOriginFileHashCheckReport();
            NotificationSender.SnackbarError(localChecklist.ReasonForFailure);
        }
        return localChecklist.ReasonForFailure == null;
    }

    private void SelectChecklistFileAction(object param)
    {
        OpenFileDialog openFile = new OpenFileDialog
        {
            Title = "选择校验信息文件",
            InitialDirectory = Settings.Current.LastUsedPath,
            CheckFileExists = true,
            CheckPathExists = true,
        };
        if (openFile.ShowDialog() == true)
        {
            Settings.Current.LastUsedPath = Path.GetDirectoryName(openFile.FileName);
            this.HashStringOrChecklistPath = openFile.FileName;
        }
    }

    public ICommand SelectChecklistFileCmd
    {
        get
        {
            this.selectChecklistFileCmd ??= new RelayCommand(this.SelectChecklistFileAction);
            return this.selectChecklistFileCmd;
        }
    }

    private async void StartCheckHashResultsAction(object param)
    {
        await this.CheckFilesHashBasedOnStringOrChecklistAsync(null);
    }

    public ICommand StartCheckHashResultsCmd
    {
        get
        {
            this.startCheckHashResultsCmd ??= new RelayCommand(this.StartCheckHashResultsAction);
            return this.startCheckHashResultsCmd;
        }
    }

    private void SelectFilesToHashAction(object param)
    {
        OpenFileDialog openFiles = new OpenFileDialog
        {
            Title = "选择文件",
            InitialDirectory = Settings.Current.LastUsedPath,
            Multiselect = true,
        };
        if (openFiles.ShowDialog() != true)
        {
            return;
        }
        string parentDir = Path.GetDirectoryName(openFiles.FileNames.First());
        Settings.Current.LastUsedPath = parentDir;
        this.BeginDisplayModels(new PathPackage(parentDir, openFiles.FileNames,
            Settings.Current.SelectedSearchMethodForDragDrop));
    }

    public ICommand SelectFilesToHashCmd
    {
        get
        {
            this.selectFilesToHashCmd ??= new RelayCommand(this.SelectFilesToHashAction);
            return this.selectFilesToHashCmd;
        }
    }

    private void SelectFolderToHashAction(object param)
    {
        OpenFolderDialog openFolders = new OpenFolderDialog()
        {
            InitialDirectory = Settings.Current.LastUsedPath,
            Multiselect = true,
        };
        if (openFolders.ShowDialog() != true)
        {
            return;
        }
        SearchMethod searchMethod = Settings.Current.SelectedSearchMethodForDragDrop;
        if (searchMethod == SearchMethod.DontSearch)
        {
            searchMethod = SearchMethod.Children;
        }
        string firstDir = openFolders.FolderNames.First();
        // firstDir 是分区根目录时 GetDirectoryName 返回 null
        string parentDir = Path.GetDirectoryName(firstDir) ?? firstDir;
        Settings.Current.LastUsedPath = parentDir;
        this.BeginDisplayModels(new PathPackage(parentDir, openFolders.FolderNames, searchMethod));
    }

    public ICommand SelectFoldersToHashCmd
    {
        get
        {
            this.selectFoldersToHashCmd ??= new RelayCommand(this.SelectFolderToHashAction);
            return this.selectFoldersToHashCmd;
        }
    }

    private void CancelDisplayedModelsAction(object param)
    {
        this.Cancellation?.Cancel();
        this.JobScheduler.CancelAll();
        // 本按钮承诺的范围包含"未开始"的作业，此类作业（State=NoState）从未入队，
        // 不在调度器的 queuedJobs/runningJobs 集合内，CancelAll 覆盖不到，必须在此全表终结。
        // 与 CancelAll 重叠的 Waiting 作业会被 MarkCanceled 重复调用，但其内部有状态守卫，
        // 幂等无害，故此处全表遍历不可省略
        foreach (HashViewModel model in HashModelStore.HashViewModels)
        {
            model.MarkCanceled();
        }
        this.Cancellation?.Dispose();
        this.Cancellation = new CancellationTokenSource();
    }

    public ICommand CancelDisplayedModelsCmd
    {
        get
        {
            this.cancelDisplayedModelsCmd ??= new RelayCommand(this.CancelDisplayedModelsAction);
            return this.cancelDisplayedModelsCmd;
        }
    }

    private void PauseDisplayedModelsAction(object param)
    {
        this.JobScheduler.PauseAll();
    }

    public ICommand PauseDisplayedModelsCmd
    {
        get
        {
            this.pauseDisplayedModelsCmd ??= new RelayCommand(this.PauseDisplayedModelsAction);
            return this.pauseDisplayedModelsCmd;
        }
    }

    private void ContinueDisplayedModelsAction(object param)
    {
        // 已暂停的由调度器唤醒，从未启动的在此启动。
        // 已结束的（含被取消的）留白给〈计算缺值项〉，本按钮不启动它们
        this.JobScheduler.ResumeAll();
        this.JobScheduler.Start(
            HashModelStore.HashViewModels.Where(i => i.State == HashState.NoState),
            ComputeIntent.FillMissing);
    }

    public ICommand ContinueDisplayedModelsCmd
    {
        get
        {
            this.continueDisplayedModelsCmd ??= new RelayCommand(this.ContinueDisplayedModelsAction);
            return this.continueDisplayedModelsCmd;
        }
    }

    private void PauseSelectedModelsAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.JobScheduler.Pause(selectedModels.Cast<HashViewModel>());
        }
    }

    private void CancelSelectedModelsAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.JobScheduler.Cancel(selectedModels.Cast<HashViewModel>());
        }
    }

    private void ContinueSelectedModelsAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.JobScheduler.Resume(selectedModels.Cast<HashViewModel>());
        }
    }

    private void RestartSelectedModelsForceAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.JobScheduler.Start(selectedModels.Cast<HashViewModel>(), ComputeIntent.Recompute);
        }
    }

    private void RestartSelectedUnsucceededModelsAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.JobScheduler.Start(selectedModels.Cast<HashViewModel>(), ComputeIntent.FillMissing);
        }
    }

    private void RestartSelectedModelsNewLineAction(object param)
    {
        if (param is IList selectedModels)
        {
            this.BeginDisplayModels(selectedModels.Cast<HashViewModel>());
        }
    }

    public GenericItemModel[] CtrlHashViewModelTaskCmds
    {
        get
        {
            this.ctrlHashViewModelTaskCmds ??= new GenericItemModel[] {
                    new GenericItemModel("暂停任务", new RelayCommand(this.PauseSelectedModelsAction)),
                    new GenericItemModel("继续任务", new RelayCommand(this.ContinueSelectedModelsAction)),
                    new GenericItemModel("取消任务", new RelayCommand(this.CancelSelectedModelsAction)),
                    new GenericItemModel("新行重算", new RelayCommand(this.RestartSelectedModelsNewLineAction)),
                    new GenericItemModel("计算缺值项", new RelayCommand(this.RestartSelectedUnsucceededModelsAction)),
                    new GenericItemModel("重新计算", new RelayCommand(this.RestartSelectedModelsForceAction)),
                };
            return this.ctrlHashViewModelTaskCmds;
        }
    }

    private void StopEnumeratingPackageAction(object param)
    {
        this.searchCancellation.Cancel();
        this.searchCancellation.Dispose();
        this.searchCancellation = new CancellationTokenSource();
    }

    public ICommand StopEnumeratingPackageCmd
    {
        get
        {
            this.stopEnumeratingPackageCmd ??= new RelayCommand(this.StopEnumeratingPackageAction);
            return this.stopEnumeratingPackageCmd;
        }
    }

    /// <summary>
    /// 改变所选行的当前导出状态
    /// </summary>
    private void ChangeCurExportState(object param, bool export)
    {
        if (param is IList selectedModels)
        {
            foreach (HashViewModel model in selectedModels)
            {
                model.CurrentInOutModel?.Export = export;
            }
        }
    }

    /// <summary>
    /// 改变所选行的所有导出状态
    /// </summary>
    private void ChangeAllExportState(object param, bool export)
    {
        if (param is IList selectedModels)
        {
            foreach (HashViewModel model in selectedModels)
            {
                if (model.AlgoInOutModels != null)
                {
                    foreach (AlgoInOutModel inOutModel in model.AlgoInOutModels)
                    {
                        inOutModel.Export = export;
                    }
                }
            }
        }
    }

    public GenericItemModel[] SwitchAlgoExportStateCmds
    {
        get
        {
            this.switchAlgoExportStateCmds ??= new GenericItemModel[]
                {
                    new GenericItemModel(
                        "启用所选行当前导出状态",
                        new RelayCommand(obj => this.ChangeCurExportState(obj, true))),
                    new GenericItemModel(
                        "取消所选行当前导出状态",
                        new RelayCommand(obj => this.ChangeCurExportState(obj, false))),
                    new GenericItemModel(
                        "启用所选行所有导出状态",
                        new RelayCommand(obj => this.ChangeAllExportState(obj, true))),
                    new GenericItemModel(
                        "取消所选行所有导出状态",
                        new RelayCommand(obj => this.ChangeAllExportState(obj, false))),
                };
            return this.switchAlgoExportStateCmds;
        }
    }

    private void SwitchDisplayedAlgoAction(object param)
    {
        if (param is object[] actionParams && actionParams.Length == 2 &&
            actionParams[0] is AlgoType algo && actionParams[1] is IList selectedModels)
        {
            foreach (HashViewModel model in selectedModels)
            {
                if (model.AlgoInOutModels != null)
                {
                    foreach (AlgoInOutModel algoModel in model.AlgoInOutModels)
                    {
                        if (algoModel.AlgoType == algo)
                        {
                            model.CurrentInOutModel = algoModel;
                            break;
                        }
                    }
                }
            }
        }
    }

    public GroupedItemModel[] SwitchDisplayedAlgoCmds
    {
        get
        {
            if (this.switchDisplayedAlgoCmds == null)
            {
                RelayCommand command = new RelayCommand(this.SwitchDisplayedAlgoAction);
                // Skip(1)：跳过 AlgoGroups 首项（总览视图），其算法与各分组重复
                this.switchDisplayedAlgoCmds = AlgorithmsModel.AlgoGroups.Skip(1).Select(
                    group => new GroupedItemModel(
                        group.GroupName,
                        group.Items.Select(
                            item => new GenericItemModel(item.AlgoName, item.AlgoType, command)).ToArray())
                ).ToArray();
            }
            return this.switchDisplayedAlgoCmds;
        }
    }

    private void AddTemporaryAlgorithmAction(object param)
    {
        if (param is not object[] actionParams || actionParams.Length != 2 ||
            actionParams[0] is not AlgoType algo || actionParams[1] is not IList selectedList)
        {
            return;
        }
        HashViewModel[] hashViewModels = selectedList.Cast<HashViewModel>().Where(
            model => model.AddAddTemporaryAlgorithm(algo)).ToArray();
        if (hashViewModels.Length > 0)
        {
            JobScheduler.Current?.Start(hashViewModels, ComputeIntent.AppendTemporary);
        }
        int modelsWithoutTemporaryAlgoCount = selectedList.Count - hashViewModels.Length;
        if (modelsWithoutTemporaryAlgoCount > 0)
        {
            NotificationSender.ShowMessageBox(
                "提示", $"未能给〈{modelsWithoutTemporaryAlgoCount}〉个任务添加临时算法：任务尚未结束，" +
                $"或其算法清单中已包含该算法。");
        }
    }

    public GroupedItemModel[] AddTemporaryAlgorithmCmds
    {
        get
        {
            if (this.addTemporaryAlgorithmCmds == null)
            {
                RelayCommand command = new RelayCommand(this.AddTemporaryAlgorithmAction);
                // Skip(1)：跳过 AlgoGroups 首项（总览视图），其算法与各分组重复
                this.addTemporaryAlgorithmCmds = AlgorithmsModel.AlgoGroups.Skip(1).Select(
                    group => new GroupedItemModel(
                        group.GroupName,
                        group.Items.Select(
                            item => new GenericItemModel(item.AlgoName, item.AlgoType, command)).ToArray())
                ).ToArray();
            }
            return this.addTemporaryAlgorithmCmds;
        }
    }

    private void ChangeAlgosExportStateAction(object param)
    {
        if (param is HashViewModel model && model.CurrentInOutModel != null)
        {
            if (Settings.Current.ExportInMainControlsChildExports)
            {
                if (model.AlgoInOutModels?.AnyItem() == true)
                {
                    bool export = !model.CurrentInOutModel.Export;
                    foreach (AlgoInOutModel inOut in model.AlgoInOutModels)
                    {
                        inOut.Export = export;
                    }
                }
            }
            else
            {
                model.CurrentInOutModel.Export = !model.CurrentInOutModel.Export;
            }
        }
    }

    public ICommand ChangeAlgosExportStateCmd
    {
        get
        {
            this.changeAlgosExportStateCmd ??= new RelayCommand(this.ChangeAlgosExportStateAction);
            return this.changeAlgosExportStateCmd;
        }
    }
}
