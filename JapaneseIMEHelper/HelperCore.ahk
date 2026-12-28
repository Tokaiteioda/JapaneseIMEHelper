class IMEHelperCore {
    __New(app) {
        this.App := app
        this.NativePath := A_ScriptDir "\JapaneseIMEHelper.Native.exe"
        this.ParentPid := ProcessExist()
        this.WorkerProcess := 0
        this.WorkerEvent := 0
        this.WorkerStopping := false
        this.Options := ""
        this.WorkerIssue := ""
        this.Failures := 0
        this.StartedAt := 0
        this.MonitorFn := this.Monitor.Bind(this)
    }

    CanSelect() {
        return !!FileExist(this.NativePath)
    }

    IsWorkerRunning() {
        return this.WorkerProcess && !this.WorkerStopping
            && DllCall("WaitForSingleObject", "Ptr", this.WorkerProcess, "UInt", 0, "UInt") = 0x102
    }

    ; Explicit saves and toggles also recover after exhausting automatic retries.
    Refresh() {
        this.Monitor(true)
    }

    Status() {
        if this.WorkerStopping
            return "正在停止选词进程。"
        if !this.App.IsEnabled()
            return "数字键直通。"
        if !this.CanSelect()
            return "数字键直通。缺少 JapaneseIMEHelper.Native.exe。"
        if !this.App.AllApps && !this.App.AllowList.Count
            return "数字键直通。允许名单为空，可在设置中勾选所有应用。"
        if this.IsWorkerRunning()
            return this.NativeStatus()
        if this.WorkerIssue != ""
            return "数字键直通。" this.WorkerIssue
        return "数字键直通。选词进程未运行。"
    }

    NativeStatus() {
        static states := Map(0, "等待输入", 1, "当前应用在允许范围外",
            2, "当前输入模式不支持选词", 3, "焦点无法确认或输入框受保护",
            4, "没有正在编辑的日语读音", 5, "尚未确认预测候选",
            6, "候选窗口已激活，沿用输入法原有操作", 7, "预测候选已就绪",
            8, "已发送 Tab，正在确认候选状态", 9, "已发送选词指令",
            10, "操作已取消", 11, "操作失败", 12, "候选编号无效",
            13, "检测结果过期或正在刷新", 14, "等待无修饰键的罗马字母",
            15, "编辑框未提供 UIA TextEdit 接口",
            16, "无法定位合成范围", 17, "未找到可见的预测菜单",
            18, "候选行编号或激活状态无法确认",
            19, "已按原键补发", 20, "权限或进程信息不可用",
            21, "安全取消，数字未补发", 22, "检测超时")
        static anchors := Map(0, "未知", 1, "UIA 合成范围", 2, "系统插入符", 3, "UIA 选择区")
        ; The worker owns the mapping. Open it read-only for this sample so a
        ; restarting worker cannot inherit a mapping kept alive by the tray.
        name := "Local\JapaneseIMEHelper.Status." this.ParentPid
        mapping := DllCall("OpenFileMappingW", "UInt", 4, "Int", 0, "Str", name, "Ptr")
        if !mapping
            return "等待选词进程发布状态。"
        try {
            view := DllCall("MapViewOfFile", "Ptr", mapping, "UInt", 4, "UInt", 0,
                "UInt", 0, "UPtr", 16, "Ptr")
            if !view
                return "暂时无法读取选词状态。"
            try {
                current := NumGet(view, 0, "Int")
                mask := NumGet(view, 4, "UInt")
                last := NumGet(view, 8, "Int")
                anchor := NumGet(view, 12, "Int")
            } finally {
                DllCall("UnmapViewOfFile", "Ptr", view)
            }
        } finally {
            DllCall("CloseHandle", "Ptr", mapping)
        }
        description := "当前状态  " states.Get(current, "状态未知")
            . "`n检测依据  " anchors.Get(anchor, "未知")
        if current = 7 {
            digits := ""
            Loop 9 {
                if mask & (1 << A_Index)
                    digits .= (digits = "" ? "" : "、") A_Index
            }
            if digits != ""
                description .= "`n可选编号  " digits
        }
        result := last = 0 ? "暂无" : states.Get(last, "未知")
        return description "`n最近一次选词判断  " result
    }

    ; Single-shot timer. Do not re-enter process/handle management during a toggle.
    Monitor(manual := false) {
        previous := A_IsCritical
        Critical("On")
        try {
            SetTimer(this.MonitorFn, 0)
            if manual {
                this.Failures := 0
                this.WorkerIssue := ""
            }
            if !manual && this.IsWorkerRunning() {
                if DllCall("GetTickCount64", "UInt64") - this.StartedAt >= 60000
                    this.Failures := 0
                SetTimer(this.MonitorFn, -1000)
                return
            }
            if !manual && this.WorkerProcess && !this.WorkerStopping {
                this.CloseWorkerHandles()
                this.ScheduleRetry("选词进程意外退出。")
            } else
                this.UpdateWorker()
            if !manual
                this.App.RefreshTip()
        } finally {
            Critical(previous)
        }
    }

    ScheduleRetry(reason) {
        static delays := [1, 2, 4]
        this.Failures++
        if this.Failures > delays.Length {
            this.WorkerIssue := reason "已停止重试。请关闭并重新启用选词。"
            return
        }
        seconds := delays[this.Failures]
        this.WorkerIssue := reason seconds " 秒后自动重试。"
        SetTimer(this.MonitorFn, -1000 * seconds)
    }

    UpdateWorker() {
        requested := this.App.IsEnabled() && this.CanSelect()
            && (this.App.AllApps || this.App.AllowList.Count)
        args := GetKeyVK(this.App.BypassKey) " " this.App.TabDelayMs " " this.App.CacheMaxAgeMs
        ; The policy is read from the saved INI. Only pass the numeric controls on the command line.
        options := args "|" this.App.AllApps "|" this.App.Diagnostics
            . "|" this.App.JoinExeList(this.App.AllowList, ",")
            . "|" this.App.JoinExeList(this.App.BlockList, ",")
        if requested && options = this.Options && this.IsWorkerRunning() {
            SetTimer(this.MonitorFn, -1000)
            return
        }
        if !this.StopWorker(this.WorkerStopping ? 0 : 300) {
            SetTimer(this.MonitorFn, -150)
            return
        }
        this.WorkerIssue := ""
        if !requested
            return
        try {
            this.StartWorker(args)
            this.Options := options
            this.StartedAt := DllCall("GetTickCount64", "UInt64")
            SetTimer(this.MonitorFn, -1000)
        } catch {
            this.ScheduleRetry("无法启动选词进程。")
        }
    }

    StartWorker(options) {
        eventName := "Local\JapaneseIMEHelper.Stop." this.ParentPid
        DllCall("SetLastError", "UInt", 0)
        stopEvent := DllCall("CreateEventW", "Ptr", 0, "Int", 1, "Int", 0, "Str", eventName, "Ptr")
        if !stopEvent
            throw OSError()
        if A_LastError = 183 {
            DllCall("CloseHandle", "Ptr", stopEvent)
            throw Error("An existing worker stop event is still in use.")
        }

        command := '"' this.NativePath '" ' this.ParentPid " " options
        commandBuffer := Buffer(StrPut(command, "UTF-16") * 2)
        StrPut(command, commandBuffer, "UTF-16")
        startup := Buffer(A_PtrSize = 8 ? 104 : 68, 0)
        NumPut("UInt", startup.Size, startup)
        processInfo := Buffer(2 * A_PtrSize + 8, 0)
        started := DllCall("CreateProcessW", "Str", this.NativePath, "Ptr", commandBuffer,
            "Ptr", 0, "Ptr", 0, "Int", 0, "UInt", 0x08000000, "Ptr", 0, "Str", A_ScriptDir,
            "Ptr", startup, "Ptr", processInfo, "Int")
        if !started {
            DllCall("CloseHandle", "Ptr", stopEvent)
            throw Error("CreateProcessW failed.")
        }
        DllCall("CloseHandle", "Ptr", NumGet(processInfo, A_PtrSize, "Ptr"))
        this.WorkerEvent := stopEvent
        this.WorkerProcess := NumGet(processInfo, 0, "Ptr")
        this.WorkerStopping := false
    }

    StopWorker(waitMs := 300) {
        if !this.WorkerProcess
            return true
        this.WorkerStopping := true
        DllCall("SetEvent", "Ptr", this.WorkerEvent)
        if DllCall("WaitForSingleObject", "Ptr", this.WorkerProcess, "UInt", waitMs, "UInt") != 0
            return false
        this.CloseWorkerHandles()
        return true
    }

    CloseWorkerHandles() {
        if this.WorkerProcess
            DllCall("CloseHandle", "Ptr", this.WorkerProcess)
        if this.WorkerEvent
            DllCall("CloseHandle", "Ptr", this.WorkerEvent)
        this.WorkerProcess := 0
        this.WorkerEvent := 0
        this.WorkerStopping := false
        this.Options := ""
    }

    Dispose() {
        SetTimer(this.MonitorFn, 0)
        this.StopWorker()
        this.CloseWorkerHandles()
    }
}
