import AppKit
import ApplicationServices

func report(_ state: String) {
    print(state)
    fflush(stdout)
}

func listen() {
    let center = DistributedNotificationCenter.default()
    for (name, state) in [("com.apple.screenIsLocked","locked"),("com.apple.screenIsUnlocked","unlocked")] {
        _ = center.addObserver(forName: Notification.Name(name), object: nil, queue: .main) { _ in report(state) }
    }
    let workspace = NSWorkspace.shared.notificationCenter
    _ = workspace.addObserver(forName: NSWorkspace.sessionDidResignActiveNotification, object: nil, queue: .main) { _ in report("locked") }
    _ = workspace.addObserver(forName: NSWorkspace.sessionDidBecomeActiveNotification, object: nil, queue: .main) { _ in report("unlocked") }
    if let state = CGSessionCopyCurrentDictionary() as? [String:Any] {
        report(state["CGSSessionScreenIsLocked"] as? Bool == true ? "locked" : "unlocked")
    }
    RunLoop.main.run()
}

func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    return AXUIElementCopyAttributeValue(element,name as CFString,&value) == .success ? value : nil
}

func place(_ args: [String]) -> Int32 {
    guard args.count == 7, AXIsProcessTrusted(), let x=Double(args[3]), let y=Double(args[4]),
          let w=Double(args[5]), let h=Double(args[6]) else { return 2 }
    let root=URL(fileURLWithPath:args[2]).resolvingSymlinksInPath().path+"/"
    for _ in 0..<12 {
        var found: [AXUIElement]=[]
        for app in NSWorkspace.shared.runningApplications {
            guard let url=app.executableURL?.resolvingSymlinksInPath(), url.path.hasPrefix(root),
                  ["firefox","firefox-bin"].contains(url.lastPathComponent) else { continue }
            let ax=AXUIElementCreateApplication(app.processIdentifier)
            AXUIElementSetMessagingTimeout(ax,0.3)
            for win in (attribute(ax,kAXWindowsAttribute) as? [AXUIElement]) ?? [] {
                if let title=attribute(win,kAXTitleAttribute) as? String, title.contains(args[1]) { found.append(win) }
            }
        }
        if found.count>1 { return 3 }
        if let win=found.first {
            var point=CGPoint(x:x,y:y), size=CGSize(width:w,height:h)
            guard let pos=AXValueCreate(.cgPoint,&point),let extent=AXValueCreate(.cgSize,&size),
                  AXUIElementSetAttributeValue(win,kAXPositionAttribute as CFString,pos) == .success,
                  AXUIElementSetAttributeValue(win,kAXSizeAttribute as CFString,extent) == .success else { return 4 }
            return 0
        }
        usleep(70000)
    }
    return 5
}
let args=CommandLine.arguments
if args.count==2 && args[1]=="watch" { listen() }
else if args.count==2 && args[1]=="access" {
    let options = ["AXTrustedCheckOptionPrompt": true] as CFDictionary
    exit(AXIsProcessTrustedWithOptions(options) ? 0 : 2)
} else { exit(place(args)) }
