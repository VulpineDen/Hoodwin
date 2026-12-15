using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

// Built independently to load both sides of an upgrade, including the older assembly version.
internal static class InstallerLanguageProbe
{
    static int Main(string[] args)
    {
        var product = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
        string directory = Path.GetDirectoryName(product.Location);
        if (File.Exists(Path.Combine(directory, "coreclr.dll")) &&
            !string.Equals(Path.GetDirectoryName(typeof(object).Assembly.Location), directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The language probe did not use the packaged runtime.");
        var profile = Activator.CreateInstance(product.GetType("HoodwinProfile", true), new object[] { Path.GetFullPath(args[1]) });
        var program = product.GetType("Program", true);
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var command = new string[args.Length - 2];
        Array.Copy(args, 2, command, 0, command.Length);
        var result = (int)program.GetMethod("InitializeLanguage", methods).Invoke(null, new object[] { command, profile });
        if (result == 0)
        {
            program.GetMethod("ReadStartupLanguage", methods).Invoke(null, new object[] { profile });
            var language = product.GetType("Hoodwin.Localization.UiLanguage", true);
            var current = language.GetProperty("Current", methods).GetValue(null);
            Console.WriteLine(language.GetProperty("Tag", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(current));
        }
        return result;
    }
}
