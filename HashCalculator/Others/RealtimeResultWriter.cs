using System;
using System.IO;
using System.Text;
using System.Threading;
using HashCalculator.Others;
using Microsoft.Extensions.Logging;

namespace HashCalculator;

/// <summary>
/// 实时导出：一轮计算开始时打开目标文件，每行计算完成后立即追加，本轮结束时关闭。<br/>
/// 写入为单写者：写盘在同一把锁内串行，文本生成放在锁外且不持锁，<br/>
/// 因此不会把"等待界面线程"的时间带进临界区，写盘先后次序不作要求。
/// </summary>
public class RealtimeResultWriter
{
    /// <summary>
    /// 写盘的同步根。临界区内只有一次写入调用，不做任何跨线程等待。
    /// </summary>
    private readonly Lock writeLock = new();

    private StreamWriter streamWriter;
    private string format;
    private string filePath;
    private int writtenFileCount;
    private bool failureReported;

    /// <summary>
    /// 当前唯一的写入器，由调度器的作业结束通知与界面控制器共同使用。
    /// </summary>
    public static RealtimeResultWriter Current { get; } = new();

    /// <summary>
    /// 打开目标文件开始本轮实时导出，已存在的内容会被截断（覆盖确认由另存为对话框负责）。<br/>
    /// 打开失败时提示一次并返回 false，本轮不再写入。
    /// </summary>
    /// <param name="targetFilePath">目标文件的完整路径。</param>
    /// <param name="template">导出模板。</param>
    /// <param name="encoding">写入使用的编码。</param>
    public bool Begin(string targetFilePath, string template, Encoding encoding)
    {
        Exception failure = null;
        lock (this.writeLock)
        {
            this.CloseCore();
            this.format = template;
            this.filePath = targetFilePath;
            this.writtenFileCount = 0;
            this.failureReported = false;
            try
            {
                FileStream fileStream = new FileStream(targetFilePath, FileMode.Create,
                    FileAccess.Write, FileShare.Read);
                // 每写一行即落盘：用户可看到实时内容，进程异常退出时已写内容也不会丢
                this.streamWriter = new StreamWriter(fileStream, encoding)
                {
                    AutoFlush = true,
                };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is ArgumentException || e is NotSupportedException)
            {
                failure = e;
            }
        }
        if (failure is null)
        {
            return true;
        }
        this.ReportFailure(failure);
        return false;
    }

    /// <summary>
    /// 追加一行的全部算法结果，仅对计算成功的行生效。<br/>
    /// 任何异常都只提示一次并在本轮停写，不向调度器的收尾流程抛出。
    /// </summary>
    /// <param name="model">刚结束计算的作业。</param>
    public void AppendFormattedText(HashViewModel model)
    {
        if (model is null || model.Result != HashResult.Succeeded)
        {
            return;
        }
        string template;
        lock (this.writeLock)
        {
            if (this.streamWriter is null)
            {
                return;
            }
            template = this.format;
        }
        string text;
        try
        {
            // 文本在界面线程生成：生成过程要遍历 AlgoInOutModels，而"添加临时算法"
            // 会在界面线程修改该集合。此处不持锁，故不会拖慢其它行的写盘
            text = Synchronization.UI.Invoke(() => model.GenerateTextInFormat(template,
                Settings.Current.SelectedOutputType, all: true, endLine: true, seeExport: false,
                casedName: false));
        }
        catch (Exception e)
        {
            this.ReportFailure(e);
            return;
        }
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        Exception writeFailure = null;
        lock (this.writeLock)
        {
            // 生成文本期间本轮可能已被收尾，此时写入对象已关闭
            if (this.streamWriter is null)
            {
                return;
            }
            try
            {
                this.streamWriter.Write(text);
                ++this.writtenFileCount;
            }
            catch (Exception e)
            {
                writeFailure = e;
                this.CloseCore();
            }
        }
        if (writeFailure is not null)
        {
            this.ReportFailure(writeFailure);
        }
    }

    /// <summary>
    /// 结束本轮实时导出：落盘并关闭文件。<br/>
    /// 返回本轮是否确实打开过写入对象；未打开（例如打开就失败）时不返回路径与个数。
    /// </summary>
    /// <param name="targetFilePath">本轮写入的目标文件路径。</param>
    /// <param name="writtenCount">本轮写出的文件个数（每个文件可能对应多行文本）。</param>
    public bool End(out string targetFilePath, out int writtenCount)
    {
        lock (this.writeLock)
        {
            targetFilePath = this.filePath;
            writtenCount = this.writtenFileCount;
            bool opened = this.streamWriter is not null;
            this.CloseCore();
            this.format = null;
            this.filePath = null;
            this.writtenFileCount = 0;
            return opened;
        }
    }

    /// <summary>
    /// 关闭并丢弃当前写入对象，调用方必须持有本类的锁。
    /// </summary>
    private void CloseCore()
    {
        if (this.streamWriter is null)
        {
            return;
        }
        try
        {
            this.streamWriter.Dispose();
        }
        catch (Exception e) when (e is IOException || e is ObjectDisposedException)
        {
            // 收尾阶段忽略：内容已逐行落盘，关不掉不影响已写入的部分
        }
        this.streamWriter = null;
    }

    /// <summary>
    /// 记录并提示一次写入失败，之后本轮不再尝试写入。
    /// </summary>
    /// <param name="exception">导致停写的异常。</param>
    private void ReportFailure(Exception exception)
    {
        App.Logger?.LogError(exception, "实时导出写入失败");
        bool alreadyReported;
        lock (this.writeLock)
        {
            alreadyReported = this.failureReported;
            this.failureReported = true;
        }
        if (alreadyReported)
        {
            return;
        }
        // 本方法可能由作业收尾线程进入，提示必须投递到界面线程且不能用同步调用
        Synchronization.UI.BeginInvoke(() =>
            NotificationSender.SnackbarWarning(
                $"实时导出写入失败，本轮后续结果将不再写入：{exception.Message}"));
    }
}
