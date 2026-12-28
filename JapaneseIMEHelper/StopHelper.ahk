#Requires AutoHotkey v2.0
#NoTrayIcon
#SingleInstance Off

DetectHiddenWindows(true)
expectedTitle := A_ScriptDir "\JapaneseIMEHelper.ahk - AutoHotkey v"
stopMessage := DllCall("RegisterWindowMessageW", "Str", "JapaneseIMEHelper.Stop.v1", "UInt")
if !stopMessage
    ExitApp(1)

for hwnd in WinGetList("ahk_class AutoHotkey") {
    target := "ahk_id " hwnd
    try {
        if InStr(WinGetTitle(target), expectedTitle) != 1 || WinGetProcessPath(target) != A_AhkPath
            continue
        PostMessage(stopMessage, 0, 0, , target)
        if !WinWaitClose(target, , 3)
            ExitApp(1)
    } catch {
        if WinExist(target)
            ExitApp(1)
    }
}
ExitApp(0)
