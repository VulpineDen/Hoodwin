using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

public static class InstallerCatalogDialogs
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);

    static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    static object Inspect(MethodInfo method, object[] arguments, Action<Form> inspect)
    {
        Exception failure = null;
        using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
        {
            timer.Tick += delegate {
                var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
                if (dialog == null) return;
                timer.Stop();
                try { inspect(dialog); }
                catch (Exception ex) { failure = ex; dialog.Close(); }
            };
            timer.Start();
            object result = method.Invoke(null, arguments);
            if (failure != null) throw failure;
            return result;
        }
    }

    public static int Check(Assembly worker, string[] tags)
    {
        int checks = 0;
        Exception failure = null;
        var desktop = CreateDesktop("HoodwinCatalog-" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        var thread = new Thread(delegate() {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
                const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
                var language = worker.GetType("Hoodwin.Setup.Language", true);
                var recovery = worker.GetType("Hoodwin.Setup.Recovery", true).GetMethod("Show", flags);
                var conflict = worker.GetType("Hoodwin.Setup.FileConflictDialog", true).GetMethod("Show", flags);
                using (var owner = new Form())
                foreach (var tag in tags)
                {
                    var row = (IDictionary<string,string>)language.GetMethod("ForTag", flags).Invoke(null, new object[] { tag });
                    int id = int.Parse(row["LangId"]);
                    var picked = Inspect(language.GetMethod("Pick", flags), new object[] { id, (uint)System.Diagnostics.Process.GetCurrentProcess().Id }, dialog => {
                        if (!Children(dialog).Any(c => c.Text == row["LanguagePrompt"]) ||
                            ((Button)dialog.AcceptButton).Text != row["OK"] || ((Button)dialog.CancelButton).Text != row["Cancel"] ||
                            Children(dialog).OfType<ComboBox>().Single().Text != row["NativeName"]) throw new Exception(tag + ": picker captions");
                        dialog.AcceptButton.PerformClick();
                    });
                    if ((int)picked != id) throw new Exception(tag + ": picker language");
                    checks++;
                    foreach (var code in new[] { 23, 24, 25 })
                    {
                        var result = Inspect(recovery, new object[] { tag, code }, dialog => {
                            var text = Children(dialog).Select(c => c.Text).ToArray();
                            if (!text.Contains(row["Prerequisite"]) || ((Button)dialog.AcceptButton).Text != row["CheckAgain"] ||
                                ((Button)dialog.CancelButton).Text != row["Cancel"] || (code == 24 && !text.Contains(row["EvergreenDownload"])))
                                throw new Exception(tag + ": prerequisite captions");
                            dialog.CancelButton.PerformClick();
                        });
                        if ((int)result != code) throw new Exception(tag + ": prerequisite cancellation");
                        checks++;
                    }
                    var decision = Inspect(conflict, new object[] { tag, @"C:\synthetic\file", owner.Handle }, dialog => {
                        var text = Children(dialog).Select(c => c.Text).ToArray();
                        if (dialog.AcceptButton != dialog.CancelButton || ((Button)dialog.CancelButton).Text != row["Cancel"] ||
                            !new[] {"ConflictPrompt","RememberReplaceAll","ReplaceOnce","ReplaceAll"}.All(k => text.Contains(row[k])))
                            throw new Exception(tag + ": replacement choices and safe default");
                        dialog.CancelButton.PerformClick();
                    });
                    if (decision.ToString() != "Cancel") throw new Exception(tag + ": replacement cancellation");
                    checks++;
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(2))) throw new TimeoutException("The private-desktop catalog dialogs did not finish.");
        CloseDesktop(desktop);
        if (failure != null) throw failure;
        return checks;
    }
}
