using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;

[assembly: AssemblyTitle("Second seat: for the friend")]
[assembly: AssemblyProduct("Second seat")]
[assembly: AssemblyVersion("0.9.1.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

static class Program { [STAThread] static void Main(string[] a) { if (a.Length > 1 && a[0] == "relay") { Relay.Run(a); return; } string number = null, word = null; bool updated = a.Length > 0 && a[0] == "updated"; if (updated) { number = Console.In.ReadLine(); word = Console.In.ReadLine(); } var app = Look.Start(); var c = new Connect(); if (updated) c.Resume(number, word); app.ShutdownMode = ShutdownMode.OnMainWindowClose; app.MainWindow = c.Window; app.Run(c.Window); } }
