using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SolidWorks.Interop.sldworks;
using PartSession = SolidWorksTemplateBatchGenerator.SolidWorksTemplateGenerator.FastPart;

namespace SolidWorksTemplateBatchGenerator;

internal sealed class QueueJob
{
    public QueueJob(string templatePath,string csvPath,string outputDirectory)
    {
        TemplatePath=Path.GetFullPath(templatePath);
        CsvPath=Path.GetFullPath(csvPath);
        OutputDirectory=Path.GetFullPath(outputDirectory);
    }
    public string TemplatePath { get; }
    public string CsvPath { get; }
    public string OutputDirectory { get; }
}
internal sealed class QueueControl
{
    public volatile bool PauseRequested,StopRequested;
    public bool Fast=true,Retry=true,Quiet=true;
    public string? LogDirectory;
}
internal sealed class QueueUpdate
{
    public int Index,Total,Success,Failed,Skipped,CurrentTotal,CurrentDone;
    public double SecondsPerPart,FreeGB;
    public string Message="",State="running";
    internal QueueUpdate Copy()=> (QueueUpdate)MemberwiseClone();
}

internal static class FastQueue
{
    const long Reserve=2L*1024*1024*1024;
    // Keep a validated copy intact while the writer or an indexer releases its handle.
    static void Publish(string temp, string final)
    {
        for(int n=0;;n++)
        {
            try
            {
                if(new FileInfo(temp).Length<=4096) throw new IOException("保存的文件不完整");
                File.Move(temp,final);
                return;
            }
            catch(IOException ex) when(n<6 && ((ex.HResult&65535)==32 || (ex.HResult&65535)==33))
            {
                Thread.Sleep(80<<n);
            }
        }
    }
    static string NewStage(string directory)
    {
        string path=Path.Combine(directory,".swgen-"+Guid.NewGuid().ToString("N").Substring(0,12));
        Directory.CreateDirectory(path);
        return path;
    }
    static void DiscardOrIsolate(ref string stage, string temp, Action<string> log)
    {
        if(!File.Exists(temp)) return;
        try { File.Delete(temp); }
        catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
        {
            log($"LOCKED\t{temp}\t保留未发布的临时文件，换用独立目录。{e.Message}");
            stage=NewStage(Path.GetDirectoryName(stage)!);
        }
    }
    static string FileName(Dictionary<string,string> row)
    {
        string key=row["ConfigName"];
        if (key.Length==0 || key.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || key.EndsWith(".") ||
            key==".." || key.StartsWith("~") || Path.IsPathRooted(key))
            throw new InvalidDataException("无效的 ConfigName "+key);
        return key.EndsWith(".SLDPRT",StringComparison.OrdinalIgnoreCase) ? key : key+".SLDPRT";
    }

    public static void Run(IReadOnlyList<QueueJob> jobs, QueueControl control, Action<QueueUpdate> onUpdate)
    {
        if (jobs.Count==0) throw new InvalidOperationException("没有母件。");
        using var gate=new Mutex(false,@"Local\SolidWorksTemplateBatchGenerator.Batch");
        try { if(!gate.WaitOne(0)) throw new InvalidOperationException("已有生成任务在运行。"); }
        catch(AbandonedMutexException) { }
        try { ProcessQueue(jobs,control,onUpdate); }
        finally { gate.ReleaseMutex(); }
    }

    static void ProcessQueue(IReadOnlyList<QueueJob> jobs, QueueControl control, Action<QueueUpdate> onUpdate)
    {
        string logDir=control.LogDirectory ?? Path.Combine(Path.GetDirectoryName(jobs[0].OutputDirectory)!,"_logs");
        Directory.CreateDirectory(logDir);
        var logPath=Path.Combine(logDir,$"Fast_{DateTime.Now:yyyyMMdd_HHmmss_fff}.log");
        using var writer=new StreamWriter(logPath,false,new UTF8Encoding(true)){AutoFlush=true};
        void Log(string line)=>writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\t{line}");
        var u = new QueueUpdate();
        void Report(string state,string message)
        {
            u.State=state; u.Message=message;
            Log($"{state}\t{u.Index+1}/{jobs.Count}\t{u.Success} OK\t{u.Failed} ERR\t{u.Skipped} SKIP\t{message}");
            onUpdate(u.Copy());
        }
        var tables = new List<CsvBatchData>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var masters=new HashSet<string>(jobs.Select(j=>j.TemplatePath),StringComparer.OrdinalIgnoreCase);
        foreach(var j in jobs)
        {
            if (!File.Exists(j.TemplatePath) || !String.Equals(Path.GetExtension(j.TemplatePath),".sldprt",StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("找不到零件母件 "+j.TemplatePath);
            var data=CsvBatchReader.LoadStrict(j.CsvPath);
            if(data.Rows.Count==0) throw new InvalidDataException("空规格表 "+j.CsvPath);
            foreach(var row in data.Rows)
            {
                string path=Path.Combine(j.OutputDirectory,FileName(row));
                if(!paths.Add(path) || masters.Contains(path)) throw new InvalidDataException("重复或与母件冲突的路径 "+path);
            }
            tables.Add(data);
            u.Total+=data.Rows.Count;
        }
        Report("running",$"共 {jobs.Count} 个母件，{u.Total} 个规格。日志 {logPath}");
        ISldWorks? sw=null;
        PartSession? part=null;
        void ClosePart() { part?.Dispose(); part=null; }
        var timer=new Stopwatch();
        int streak=0;
        try
        {
            for(int k=0;k<jobs.Count && !control.StopRequested;k++)
            {
                var job=jobs[k]; var table=tables[k];
                var drive=new DriveInfo(Path.GetPathRoot(job.OutputDirectory)!);
                u.Index=k; u.CurrentTotal=table.Rows.Count; u.CurrentDone=0;
                var work=new List<Dictionary<string,string>>();
                foreach(var row in table.Rows)
                {
                    var existing=new FileInfo(Path.Combine(job.OutputDirectory,FileName(row)));
                    if (!existing.Exists) work.Add(row);
                    else if (existing.Length<=4096) throw new IOException("发现不完整的旧文件，已保留原件 "+existing.FullName);
                    else { u.Skipped++; u.CurrentDone++; }
                }
                u.FreeGB=drive.AvailableFreeSpace/1073741824d;
                Report("running",$"{Path.GetFileNameWithoutExtension(job.TemplatePath)}  已有 {u.CurrentDone} 件，待生成 {work.Count} 件");
                if(work.Count==0) continue;
                Directory.CreateDirectory(job.OutputDirectory);
                string stage=NewStage(job.OutputDirectory);
                try
                {
                    foreach(var row in work)
                    {
                        string? waitState=null;
                        while(!control.StopRequested)
                        {
                            var free=drive.AvailableFreeSpace;
                            u.FreeGB=free/1073741824d;
                            if(!control.PauseRequested && free>=Reserve) break;
                            ClosePart();
                            string reason=free<Reserve ? "lowdisk" : "paused";
                            if(waitState!=reason) Report(reason,reason=="lowdisk"?"空间不足 2 GB，释放空间后自动继续":"已暂停，可点击继续");
                            waitState=reason;
                            Thread.Sleep(500);
                        }
                        if(control.StopRequested) break;
                        string name=FileName(row);
                        string final=Path.Combine(job.OutputDirectory,name);
                        string? failure=null;
                        timer.Start();
                        int attempts=control.Retry?2:1;
                        for(int attempt=0;attempt<attempts;attempt++)
                        {
                            string temp=Path.Combine(stage,name);
                            try
                            {
                                sw ??= SolidWorksTemplateGenerator.BatchApplication();
                                if(attempt>0 || !control.Fast) ClosePart();
                                part ??= new PartSession(sw,job.TemplatePath,table.Headers,control.Quiet && attempt==0);
                                part.SaveRow(row,temp);
                                if(attempt>0 || !control.Fast) ClosePart();
                                Publish(temp,final);
                                failure=null; break;
                            }
                            catch(Exception ex)
                            {
                                failure=ex.Message;
                                Log($"ATTEMPT\t{attempt+1}\t{name}\t{ex.GetType().Name} 0x{ex.HResult:X8} {failure}");
                                ClosePart();
                                DiscardOrIsolate(ref stage,temp,Log);
                                if(ex is COMException) sw=null;
                                if(control.Retry && (ex is IOException || ex is UnauthorizedAccessException))
                                    attempts=3;
                                if(attempt+1<attempts)
                                {
                                    Log($"RETRY\t{name}\t{failure}");
                                    Thread.Sleep(attempt==0?350:1600);
                                }
                            }
                        }
                        timer.Stop();
                        u.CurrentDone++;
                        if(failure==null) {u.Success++;streak=0;} else {u.Failed++;streak++;}
                        u.SecondsPerPart=timer.Elapsed.TotalSeconds/(u.Success+u.Failed);
                        Report("running",failure==null ? "成功  "+name : "失败  "+name+"  "+failure);
                        if(streak>=3)
                            throw new InvalidOperationException("连续 3 个规格重试后仍失败，队列已停止，详情见 "+logPath);
                    }
                }
                finally
                {
                    ClosePart();
                    try { Directory.Delete(stage,false); }
                    catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
                    { Log($"CLEANUP\t{stage}\t{e.Message}"); }
                }
            }
            Report(control.StopRequested?"stopped":u.Failed==0?"done":"failed",
                control.StopRequested?"已在当前规格结束后停止，下次启动自动跳过已有文件。":
                u.Failed==0?"全部规格处理完毕。":"部分规格生成失败，请查看日志 "+logPath);
        }
        catch(Exception e) { Log("ERROR\t"+e); throw; }
        finally { ClosePart(); if(sw!=null && Marshal.IsComObject(sw)) Marshal.ReleaseComObject(sw); }
    }
}
