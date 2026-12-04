#!/usr/bin/env python3
"""Supplemental structure checks; run the Windows native test for UIA behavior."""
from pathlib import Path
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[2]
p = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"
x = "{http://schemas.microsoft.com/winfx/2006/xaml}"
main = next(e for e in ET.parse(root / "LaunchFlow/UI/Shell/MainWindow.xaml").iter(p + "TabControl")
            if e.get(x + "Name") == "MainTabs")
template = main.find(p + "TabControl.Template")
assert template is not None
hosts = [e for e in template.iter(p + "TabPanel") if e.get("IsItemsHost") == "True"]
assert len(hosts) == 1, "MainTabs must realize its tab containers"
assert all(hosts[0].get(k) == v for k, v in {
    "Height": "0", "Opacity": "0", "IsHitTestVisible": "False",
    "Focusable": "False", "KeyboardNavigation.TabNavigation": "None"}.items())
presenters = [e for e in template.iter(p + "ContentPresenter")
              if e.get(x + "Name") == "PART_SelectedContentHost"]
assert len(presenters) == 1 and presenters[0].get("ContentSource") == "SelectedContent"
style = main.find(p + "TabControl.ItemContainerStyle")
assert style is not None
assert style[0].get("BasedOn") == "{StaticResource {x:Type TabItem}}", "Keep inherited application TabItem styling"
setters = {e.get("Property"): e.get("Value") for e in style.iter(p + "Setter")}
assert setters.get("Focusable") == "False" and setters.get("IsTabStop") == "False"
print("PASS MainTabs source contract (supplemental; native UIA execution required)")
