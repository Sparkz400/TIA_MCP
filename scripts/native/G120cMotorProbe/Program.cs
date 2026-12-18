using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.DFI;
using Siemens.Engineering.MC.Drives.Enums;

// Reproduces the G-007 answer (docs/reference/openness-gaps.md): on a fresh SINAMICS G120C PN the motor read fails
// until a motor type is set; after SetMotorType it reads and projects. Starts its own Portal without UI and creates
// its own project in the folder given as the only argument; it never attaches to another Portal.
// Usage: G120cMotorProbe.exe <empty folder>
internal static class Program
{
    private const string Api = @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
    private const string G120C = "OrderNumber:6SL3210-1KE21-3AF1/4.7.14";

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string path = Path.Combine(Api, name + ".dll");
            return name.StartsWith("Siemens.Engineering", StringComparison.Ordinal) && File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        if (args.Length != 1) { Console.WriteLine("Usage: G120cMotorProbe.exe <empty folder>"); return 2; }
        try { Run(args[0]); return 0; } catch (Exception ex) { Console.WriteLine("FATAL " + ex); return 1; }
    }

    private static void Run(string dir)
    {
        using (var portal = new TiaPortal(TiaPortalMode.WithoutUserInterface))
        {
            var project = portal.Projects.Create(new DirectoryInfo(dir), "G120cMotorProbe");
            var device = project.Devices.CreateWithItem(G120C, "G120C", "G120C_Station");
            var item = All(device.DeviceItems).First(i => i.GetService<DriveObjectContainer>() != null);
            var projection = item.GetService<DriveObjectContainer>().DriveObjects.First().GetService<DriveFunctionInterface>().HardwareProjection;
            Console.WriteLine("Drive item: " + item.TypeIdentifier);

            Read("fresh device", projection);
            Try("SetMotorType(InductionMotor, 0)", () => { projection.SetMotorType(MotorType.InductionMotor, 0); return "ok"; });
            Read("after SetMotorType", projection);
            Try("ProjectMotorConfiguration(nameplate, 0)", () =>
            {
                var configuration = projection.GetCurrentMotorConfiguration(0);
                var values = new Dictionary<string, string> { ["p304"] = "400", ["p305"] = "2.6", ["p307"] = "1.1", ["p311"] = "1440" };
                foreach (var entry in configuration.RequiredConfigurationEntries)
                    if (values.TryGetValue(entry.Name, out var value))
                        entry.Value = Convert.ChangeType(value, entry.Value?.GetType() ?? typeof(string), CultureInfo.InvariantCulture);
                projection.ProjectMotorConfiguration(configuration, 0);
                return "ok";
            });
            Read("after ProjectMotorConfiguration", projection);
            project.Close();
        }
    }

    private static void Read(string label, HardwareProjection projection)
    {
        Console.WriteLine("=== " + label);
        foreach (ushort dataSet in new ushort[] { 0, 1 })
            Try("GetCurrentMotorConfiguration(" + dataSet + ")", () =>
            {
                var c = projection.GetCurrentMotorConfiguration(dataSet);
                return c == null ? "null" : string.Join(", ", c.RequiredConfigurationEntries.Select(e => e.Name + "=" + Convert.ToString(e.Value, CultureInfo.InvariantCulture)))
                    + " (optional " + c.OptionalConfigurationEntries.Count + ")";
            });
        Try("GetCurrentEncoderConfiguration(0)", () =>
        {
            var c = projection.GetCurrentEncoderConfiguration(0);
            return c == null ? "null" : "required " + c.RequiredConfigurationEntries.Count + ", types " + c.EncoderTypes.Count;
        });
    }

    private static void Try(string label, Func<object> read)
    {
        try { Console.WriteLine(label + ": " + read()); }
        catch (EngineeringTargetInvocationException ex) { Console.WriteLine(label + ": " + ex.GetType().Name + ": " + ex.Message.Replace(Environment.NewLine, " ")); }
    }

    private static IEnumerable<DeviceItem> All(DeviceItemComposition items) => items.SelectMany(i => new[] { i }.Concat(All(i.DeviceItems)));
}
