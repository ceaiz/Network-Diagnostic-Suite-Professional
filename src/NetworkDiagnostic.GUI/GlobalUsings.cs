// Global using aliases: the GUI mixes WPF and WinForms (WinForms is used only for the
// tray NotifyIcon), and both frameworks define several identically-named types. These
// aliases pick the WPF flavor everywhere by default; TrayService refers to WinForms
// types explicitly.
global using System.Globalization;
global using Application = System.Windows.Application;
global using UserControl = System.Windows.Controls.UserControl;
global using MouseEventArgs = System.Windows.Input.MouseEventArgs;
global using MessageBox = System.Windows.MessageBox;
global using Brushes = System.Windows.Media.Brushes;
