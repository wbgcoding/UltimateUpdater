using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

public class ServiceReaderParsingTests
{
    private const string WindowsDirectory = @"C:\Windows";
    private const string Host = @"C:\Windows\System32\svchost.exe";
    private const string Dll = @"C:\Program Files\Example\service.dll";

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(1, 0, null)]
    [InlineData(2, null, StartupServiceStartType.Automatic)]
    [InlineData(2, 0, StartupServiceStartType.Automatic)]
    [InlineData(2, 1, StartupServiceStartType.AutomaticDelayed)]
    [InlineData(3, 1, StartupServiceStartType.Manual)]
    [InlineData(4, 1, StartupServiceStartType.Disabled)]
    [InlineData(5, 0, null)]
    public void Start_and_delayed_autostart_determine_the_start_type(int start, int? delayed, StartupServiceStartType? expected)
    {
        Assert.Equal(expected, ServiceReader.ParseStartType(start, delayed));
    }

    [Theory]
    [InlineData(0x01, false)]
    [InlineData(0x02, false)]
    [InlineData(0x10, true)]
    [InlineData(0x20, true)]
    [InlineData(0x50, true)]
    [InlineData(0x60, true)]
    [InlineData(0xD0, false)]
    [InlineData(0xE0, false)]
    [InlineData(0x110, false)]
    public void Only_the_requested_user_mode_service_types_are_listed(int type, bool expected)
    {
        Assert.Equal(expected, ServiceReader.IsSupportedServiceType(type));
    }

    [Theory]
    [InlineData("Service_a91F", "Service")]
    [InlineData("service_a91f", "service")]
    [InlineData("Service_other", null)]
    [InlineData("Other_abcd", null)]
    [InlineData("Service", null)]
    public void Only_a_hexadecimal_instance_of_a_known_template_is_folded_back(string name, string? expected)
    {
        var templates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Service" };

        Assert.Equal(expected, ServiceReader.TemplateOf(name, templates));
    }

    [Theory]
    [InlineData(Host + " -k Example")]
    [InlineData("\"" + Host + "\" -K Example -p")]
    [InlineData("svchost.exe -k Example")]
    public void A_shared_svchost_service_uses_its_dll_as_its_image(string command)
    {
        var image = ServiceReader.ResolveImagePath(command, WindowsDirectory, () => $"\"{Dll}\"", _ => false);

        Assert.Equal(Dll, image);
    }

    [Fact]
    public void A_shared_svchost_service_without_a_dll_has_no_known_image()
    {
        Assert.Null(ServiceReader.ResolveImagePath(Host + " -k Example", WindowsDirectory, () => null, _ => false));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Example\\service.exe\" --mode background", @"C:\Program Files\Example\service.exe")]
    [InlineData(@"C:\Program Files\Example\service.exe --mode background", @"C:\Program Files\Example\service.exe")]
    [InlineData(@"\SystemRoot\System32\example.exe", @"C:\Windows\System32\example.exe")]
    [InlineData(Host + " --help", Host)]
    public void Standalone_services_keep_the_executable_path_without_arguments(string command, string expected)
    {
        var image = ServiceReader.ResolveImagePath(command, WindowsDirectory,
            () => throw new InvalidOperationException("The standalone service should not read a service DLL."), _ => false);

        Assert.Equal(expected, image);
    }

    [Theory]
    [InlineData(null, null, "ExampleService")]
    [InlineData("", null, "ExampleService")]
    [InlineData("Example Display", null, "Example Display")]
    [InlineData("@example.dll,-123", "Localized display", "Localized display")]
    [InlineData("@missing.dll,-123", null, "ExampleService")]
    public void Display_names_fall_back_to_the_service_key_if_the_resource_cannot_be_loaded(
        string? value, string? resource, string expected)
    {
        var name = ServiceReader.ResolveDisplayName("ExampleService", value, _ => resource);

        Assert.Equal(expected, name);
    }
}

[Trait("Layer", "Integration")]
public class ServiceReaderTests
{
    [Fact]
    public void The_real_inventory_includes_running_windows_services_and_excludes_drivers()
    {
        var entries = new ServiceReader(new LoggingService(_ => { })).Read();

        var schedule = Assert.Single(entries, entry => entry.ServiceName == "Schedule");
        var eventLog = Assert.Single(entries, entry => entry.ServiceName == "EventLog");

        Assert.True(schedule.IsRunning);
        Assert.True(eventLog.IsRunning);
        Assert.DoesNotContain(entries, entry => string.Equals(entry.ServiceName, "Tcpip", StringComparison.OrdinalIgnoreCase));
    }
}
