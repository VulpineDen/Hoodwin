using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Principal;
using System.Text;

// Host the packaged coordinator with disposable paths and no prerequisite, player or registry operations.
internal static class InstallerRejectionProbe
{
    static Type package;

    static object Call(string method, params object[] arguments)
    {
        try { return package.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, arguments); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }

    static int Run(string[] args, TextWriter output)
    {
        string worker = args[0], scenario = args[1], folder = args[2];
        if (scenario == "empty-receipt") return 33;
        if (scenario == "profile")
        {
            Call("ValidateDestination", Path.Combine(folder, "child"), folder);
            throw new Exception("The shared profile was accepted.");
        }
        if (scenario == "native")
        {
            try { using (File.OpenRead(Path.Combine(folder, "missing.file"))) { } }
            catch (FileNotFoundException ex)
            {
                File.WriteAllText(Path.Combine(folder, "native.txt"), ex.Message);
                throw;
            }
            throw new Exception("The missing fixture file exists.");
        }

        string name = "Hoodwin.Setup." + Guid.NewGuid().ToString("N");
        using (var identity = WindowsIdentity.GetCurrent())
        using (var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        using (var child = Process.Start(new ProcessStartInfo(worker, "files " + name + " " + identity.User.Value)
            { UseShellExecute = false, CreateNoWindow = true }))
        {
            var connecting = pipe.BeginWaitForConnection(null, null);
            if (!connecting.AsyncWaitHandle.WaitOne(15000)) throw new IOException("File worker did not connect.");
            pipe.EndWaitForConnection(connecting);
            using (var input = new BinaryReader(pipe, Encoding.UTF8, true))
            using (var writer = new BinaryWriter(pipe, Encoding.UTF8, true))
            {
                writer.Write(folder);
                writer.Write("install");
                writer.Flush();
                try
                {
                    if ((string)Call("ReadWorkerResponse", input) == "ready")
                    {
                        writer.Write("rollback");
                        writer.Flush();
                    }
                }
                catch
                {
                    if (!child.WaitForExit(15000) || child.ExitCode != 26)
                        throw new Exception("The packaged file worker did not return 26.");
                    throw;
                }
                throw new Exception("Expected a file-worker rejection.");
            }
        }
    }

    static int Main(string[] args)
    {
        // The shipping macro supplies --wizard <tag>; the first command argument is the built worker.
        package = Assembly.LoadFrom(args[2]).GetType("Hoodwin.Setup.Package", true);
        return (int)Call("ReportResult", args, new Func<string[], TextWriter, int>(Run));
    }
}
