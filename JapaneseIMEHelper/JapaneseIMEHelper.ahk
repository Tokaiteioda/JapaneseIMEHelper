#Requires AutoHotkey v2.0
#SingleInstance Ignore
#Include HelperCore.ahk

Persistent
KeyHistory(0)
App := JapaneseIMEHelperApp()

class JapaneseIMEHelperApp {
    __New() {
        this.ConfigPath := A_ScriptDir "\config.ini"
        this.StartupLink := A_Startup "\JapaneseIMEHelper.lnk"
        this.StartupArgs := '/ErrorStdOut "' A_ScriptFullPath '"'
        this.Paused := false
        this.SettingsGui := 0
        this.StatusGui := 0
        this.StatusFn := this.UpdateStatus.Bind(this)
        this.HotkeyText := "未注册"
        this.HotkeyId := 0x30A1
        this.ToggleRegistered := false
        firstRun := !FileExist(this.ConfigPath)
        this.ReadSettings(firstRun)
        if firstRun {
            try this.SaveSettings()
            catch {
                MsgBox("无法创建 config.ini。请将程序解压到有写入权限的文件夹后重试。", "JapaneseIMEHelper", "Iconx")
                ExitApp(1)
            }
        }

        message := DllCall("RegisterWindowMessageW", "Str", "JapaneseIMEHelper.Stop.v1", "UInt")
        if message
            OnMessage(message, this.Stop.Bind(this))

        this.Core := IMEHelperCore(this)
        OnExit(this.OnExit.Bind(this))
        this.BuildTray()
        this.RegisterToggleHotkey()
        this.Refresh()
    }

    IsEnabled() {
        return this.Enabled && !this.Paused
    }

    BuildTray() {
        tray := A_TrayMenu
        tray.Delete()
        tray.Add("当前检测状态", (*) => this.ShowStatus())
        tray.Add("设置", (*) => this.ShowSettings())
        tray.Default := "设置"
        tray.Add()
        tray.Add("请求启用数字选词", (*) => this.ToggleEnabled())
        tray.Add("临时暂停", (*) => this.TogglePaused())
        tray.Add()
        tray.Add("退出", this.Stop.Bind(this))
    }

    RegisterToggleHotkey() {
        ; Windows reserves F12 for debugger use. MOD_NOREPEAT prevents toggling on repeats.
        for shortcut in [{Name: "F11", Vk: 0x7A}, {Name: "F9", Vk: 0x78}] {
            if !DllCall("RegisterHotKey", "Ptr", A_ScriptHwnd, "Int", this.HotkeyId,
                "UInt", 0x4003, "UInt", shortcut.Vk, "Int")
                continue
            this.ToggleRegistered := true
            this.HotkeyText := "Ctrl + Alt + " shortcut.Name
            OnMessage(0x0312, this.OnToggleHotkey.Bind(this))
            return
        }
    }

    OnToggleHotkey(id, *) {
        if id = this.HotkeyId
            this.ToggleEnabled()
    }

    Refresh() {
        this.Core.Refresh()
        if this.Enabled
            A_TrayMenu.Check("请求启用数字选词")
        else
            A_TrayMenu.Uncheck("请求启用数字选词")
        if this.Paused
            A_TrayMenu.Check("临时暂停")
        else
            A_TrayMenu.Uncheck("临时暂停")
        this.RefreshTip()
    }

    RefreshTip() {
        A_IconTip := "JapaneseIMEHelper · " this.SelectionState()
    }

    SelectionState() {
        if this.Paused
            return "已暂停"
        if !this.Core.CanSelect()
            return "缺少选词程序，数字键直通"
        if this.Enabled && !this.Core.IsWorkerRunning()
            return "已请求启用，数字键直通"
        return this.Enabled ? "已启用" : "已禁用"
    }

    ToggleEnabled(*) {
        previous := this.Enabled
        this.Enabled := !previous
        try this.SaveSettings()
        catch as err {
            this.Enabled := previous
            MsgBox("无法保存设置。`n" err.Message, "JapaneseIMEHelper", "Iconx")
            return
        }
        this.Refresh()
        if this.SettingsGui
            this.SettingsGui["Enabled"].Value := this.Enabled
    }

    TogglePaused() {
        this.Paused := !this.Paused
        this.Refresh()
    }

    ShowStatus() {
        if !this.StatusGui {
            panel := Gui("+AlwaysOnTop +ToolWindow", "JapaneseIMEHelper · 检测状态")
            panel.SetFont("s10", "Microsoft YaHei UI")
            panel.Add("Text", "vReading w460 r7")
            panel.Add("Text", "w460", "回到输入框即可查看检测结果。全局开关  " this.HotkeyText)
            panel.OnEvent("Close", (*) => this.CloseStatus())
            panel.OnEvent("Escape", (*) => this.CloseStatus())
            this.StatusGui := panel
        }
        this.UpdateStatus()
        this.StatusGui.Show("NoActivate")
        SetTimer(this.StatusFn, 350)
    }

    UpdateStatus() {
        if this.StatusGui
            this.StatusGui["Reading"].Text := this.SelectionState() "`n" this.Core.Status()
    }

    CloseStatus() {
        SetTimer(this.StatusFn, 0)
        panel := this.StatusGui
        this.StatusGui := 0
        panel.Destroy()
    }

    ShowSettings() {
        if this.SettingsGui {
            this.SettingsGui.Show()
            return
        }
        settingsGui := Gui(, "JapaneseIMEHelper 设置")
        settingsGui.SetFont("s10", "Microsoft YaHei UI")
        if !this.Core.CanSelect()
            settingsGui.Add("Text", "w440", "缺少选词程序。可先保存设置，恢复程序后再启用。")
        settingsGui.Add("Checkbox", "vEnabled Checked" Integer(this.Enabled), "请求启用数字选词")
        settingsGui.Add("Checkbox", "vAutoStart Checked" Integer(this.OwnsStartupLink()), "登录 Windows 后自动启动")
        allApps := settingsGui.Add("Checkbox", "vAllApps Checked" Integer(this.AllApps),
            "在所有应用中自动检测（取消勾选后仅检测下方允许的应用）")
        settingsGui.Add("Text", "w440", "允许的应用程序（每行一个 .exe 文件名）")
        allowed := settingsGui.Add("Edit", "vAllowList w440 r3", this.JoinExeList(this.AllowList, "`n"))
        allowed.Enabled := !this.AllApps
        allApps.OnEvent("Click", (control, *) => allowed.Enabled := !control.Value)
        settingsGui.Add("Text", "w440", "排除的应用程序（每行一个 .exe 文件名，始终优先）")
        settingsGui.Add("Edit", "vBlockList w440 r3", this.JoinExeList(this.BlockList, "`n"))
        settingsGui.Add("Checkbox", "vDiagnostics Checked" Integer(this.Diagnostics),
            "在本地保存匿名诊断汇总（不记录正文或按键）")
        settingsGui.Add("Text", "w440", "按住临时绕过键再按数字，即可使用原始按键行为。")
        settingsGui.Add("DropDownList", "vBypassKey Choose" this.BypassIndex(this.BypassKey), this.BypassKeys())
        settingsGui.Add("Text", "w440", "Tab 后的处理延迟（0–80 毫秒）")
        settingsGui.Add("Edit", "vTabDelayMs w70 Number Limit2", this.TabDelayMs)
        settingsGui.Add("Text", "w440", "全局开关  " this.HotkeyText)
        settingsGui.Add("Button", "Default w90", "保存").OnEvent("Click", (*) => this.SaveGui())
        settingsGui.Add("Button", "x+10 w90", "取消").OnEvent("Click", (*) => this.CloseSettings())
        settingsGui.OnEvent("Close", (*) => this.CloseSettings())
        settingsGui.OnEvent("Escape", (*) => this.CloseSettings())
        this.SettingsGui := settingsGui
        settingsGui.Show()
    }

    SaveGui() {
        fields := this.SettingsGui.Submit(false)
        try {
            allowList := this.ParseExeList(this.SettingsGui["AllowList"].Value)
            blockList := this.ParseExeList(fields.BlockList)
            delayMs := this.BoundedNumber(fields.TabDelayMs, 0, 80)
            startChanged := fields.AutoStart != this.OwnsStartupLink()
            if startChanged && fields.AutoStart && FileExist(this.StartupLink)
                throw Error("启动文件夹中已有同名快捷方式。")
        } catch as err {
            MsgBox(err.Message, "JapaneseIMEHelper", "Iconx")
            return
        }

        previous := {Enabled: this.Enabled, AllApps: this.AllApps, Diagnostics: this.Diagnostics,
            AllowList: this.AllowList, BlockList: this.BlockList,
            BypassKey: this.BypassKey, TabDelayMs: this.TabDelayMs}
        this.Enabled := !!fields.Enabled
        this.AllApps := !!fields.AllApps
        this.Diagnostics := !!fields.Diagnostics
        this.AllowList := allowList
        this.BlockList := blockList
        this.BypassKey := fields.BypassKey
        this.TabDelayMs := delayMs
        try this.SaveSettings()
        catch as err {
            this.Enabled := previous.Enabled
            this.AllApps := previous.AllApps
            this.Diagnostics := previous.Diagnostics
            this.AllowList := previous.AllowList
            this.BlockList := previous.BlockList
            this.BypassKey := previous.BypassKey
            this.TabDelayMs := previous.TabDelayMs
            MsgBox("无法保存设置。`n" err.Message, "JapaneseIMEHelper", "Iconx")
            return
        }
        this.Refresh()
        if startChanged {
            try this.SetStartup(fields.AutoStart)
            catch as err {
                MsgBox("选词设置已保存。开机启动设置更新失败。`n" err.Message, "JapaneseIMEHelper", "Iconx")
                return
            }
        }
        this.CloseSettings()
    }

    CloseSettings() {
        if !this.SettingsGui
            return
        settingsGui := this.SettingsGui
        this.SettingsGui := 0
        settingsGui.Destroy()
    }

    ReadSettings(firstRun := false) {
        this.Enabled := IniRead(this.ConfigPath, "Selection", "Enabled", "1") = "1"
        ; A legacy file without AllApps keeps its original restrictions.
        this.AllApps := IniRead(this.ConfigPath, "Selection", "AllApps", firstRun ? "1" : "0") = "1"
        this.Diagnostics := IniRead(this.ConfigPath, "Selection", "Diagnostics", "0") = "1"
        try this.AllowList := this.ParseExeList(IniRead(this.ConfigPath, "Selection", "AllowList", ""))
        catch {
            this.AllowList := this.ParseExeList("")
            this.Enabled := false
        }
        try this.BlockList := this.ParseExeList(IniRead(this.ConfigPath, "Selection", "BlockList", ""))
        catch {
            this.BlockList := this.ParseExeList("")
            this.Enabled := false
        }
        this.BypassKey := this.BypassKeys()[this.BypassIndex(IniRead(this.ConfigPath, "Selection", "BypassKey", "F2"))]
        try this.TabDelayMs := this.BoundedNumber(IniRead(this.ConfigPath, "Selection", "TabDelayMs", "15"), 0, 80)
        catch
            this.TabDelayMs := 15
        try this.CacheMaxAgeMs := this.BoundedNumber(IniRead(this.ConfigPath, "Selection", "CacheMaxAgeMs", "100"), 20, 500)
        catch
            this.CacheMaxAgeMs := 100
    }

    SaveSettings() {
        data := "[Selection]`r`n"
            . "Enabled=" Integer(this.Enabled) "`r`n"
            . "AllApps=" Integer(this.AllApps) "`r`n"
            . "AllowList=" this.JoinExeList(this.AllowList, ",") "`r`n"
            . "BlockList=" this.JoinExeList(this.BlockList, ",") "`r`n"
            . "Diagnostics=" Integer(this.Diagnostics) "`r`n"
            . "BypassKey=" this.BypassKey "`r`n"
            . "TabDelayMs=" this.TabDelayMs "`r`n"
            . "CacheMaxAgeMs=" this.CacheMaxAgeMs "`r`n"
        temporary := this.ConfigPath "." ProcessExist() ".tmp"
        try {
            file := FileOpen(temporary, "w", "UTF-16")
            try file.Write(data)
            finally file.Close()
            FileMove(temporary, this.ConfigPath, true)
        } finally {
            if FileExist(temporary)
                FileDelete(temporary)
        }
    }

    ParseExeList(value) {
        result := Map()
        result.CaseSense := "Off"
        for name in StrSplit(value, [",", "`n"]) {
            name := Trim(name, " `t`r")
            if name = ""
                continue
            if !RegExMatch(name, "i)^[^\x00-\x1F\\/:*?" Chr(34) "<>|=\[\]]+\.exe$")
                throw Error("请输入有效的 .exe 文件名。`n" name)
            result[name] := true
        }
        return result
    }

    JoinExeList(executables, delimiter) {
        result := ""
        for name in executables
            result .= (result = "" ? "" : delimiter) name
        return result
    }

    BoundedNumber(value, min, max) {
        if !RegExMatch(value, "^\d+$") || StrLen(value) > 3 || value < min || value > max
            throw Error("请输入 " min " 至 " max " 范围内的整数。")
        return Integer(value)
    }

    BypassKeys() {
        return ["F2", "F4", "F11", "F12"]
    }

    BypassIndex(key) {
        for index, supported in this.BypassKeys() {
            if key = supported
                return index
        }
        return 1
    }

    OwnsStartupLink() {
        if !FileExist(this.StartupLink)
            return false
        try {
            FileGetShortcut(this.StartupLink, &target, , &arguments)
            return target = A_AhkPath && arguments = this.StartupArgs
        } catch {
            return false
        }
    }

    SetStartup(enabled) {
        if enabled
            FileCreateShortcut(A_AhkPath, this.StartupLink, A_ScriptDir, this.StartupArgs, "JapaneseIMEHelper")
        else if this.OwnsStartupLink()
            FileDelete(this.StartupLink)
    }

    Stop(*) {
        ExitApp()
    }

    OnExit(*) {
        if this.ToggleRegistered
            DllCall("UnregisterHotKey", "Ptr", A_ScriptHwnd, "Int", this.HotkeyId, "Int")
        try this.Core.Dispose()
    }
}
