using System.Text;
using System.Text.Json;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

/// <summary>What the elevated worker accepts as a custom task payload. A fake probe answers every folder question.</summary>
public class CustomTaskWorkerValidationTests
{
    private static readonly CustomCleanupPathValidatorTests.FakeProbe Probe = new();
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static CustomCleanupTask Task(string source = @"D:\Archive") => new()
    {
        Id = Guid.NewGuid(),
        Name = "Admin task",
        SourceFolder = source,
        Action = CustomTaskAction.Delete,
        RunElevated = true,
    };

    private static CustomTaskPayloadCheck Check(CustomCleanupTask task) => Check(JsonSerializer.SerializeToElement(task, Wire));

    private static CustomTaskPayloadCheck Check(JsonElement payload) => CustomTaskWorker.Check(payload, Probe);

    [Fact]
    public void A_whole_valid_task_is_accepted()
    {
        var check = Check(Task());

        Assert.NotNull(check.Task);
        Assert.Null(check.ReasonKey);
        Assert.True(check.Task!.RunElevated);
    }

    [Fact]
    public void A_payload_without_RunElevated_is_refused()
    {
        var task = Task();
        task.RunElevated = false;

        var check = Check(task);

        Assert.Null(check.Task);
        Assert.Equal("CleanupTargetFailed", check.ReasonKey);
    }

    [Fact]
    public void The_recycle_bin_is_refused_with_administrator_rights()
    {
        var task = Task();
        task.Action = CustomTaskAction.RecycleBin;

        Assert.Equal("CustomTaskElevatedNoRecycle", Check(task).ReasonKey);
    }

    [Theory]
    [InlineData(@"C:\Users\guest\Documents")]
    [InlineData(@"C:\Users\guest")]
    [InlineData(@"D:\Profiles\MovedProfile\Downloads")]
    public void A_source_in_another_profile_is_refused(string source) =>
        Assert.Equal("CustomTaskPathOtherUser", Check(Task(source)).ReasonKey);

    [Fact]
    public void A_destination_in_another_profile_is_refused()
    {
        var task = Task();
        task.Action = CustomTaskAction.Move;
        task.DestinationFolder = @"C:\Users\guest\Archive";

        Assert.Equal("CustomTaskPathOtherUser", Check(task).ReasonKey);
    }

    [Fact]
    public void The_own_profile_stays_reachable()
    {
        Assert.NotNull(Check(Task(@"C:\Users\someone\AppData\Local\Tool\Logs")).Task);
    }

    [Theory]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Program Files\App")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\")]
    public void A_blocklisted_folder_stays_refused_with_RunElevated(string source) =>
        Assert.Equal("CustomTaskPathBlocked", Check(Task(source)).ReasonKey);

    [Fact]
    public void An_admin_only_folder_is_accepted_only_with_RunElevated()
    {
        Assert.NotNull(Check(Task(@"D:\Admin")).Task);

        var plain = CustomCleanupPathValidator.Validate(@"D:\Admin", CustomPathRole.Source,
            filtered: false, action: CustomTaskAction.Delete, Probe);
        Assert.Equal("CustomTaskPathNeedsAdmin", plain.ReasonKey);
    }

    [Fact]
    public void An_unknown_field_is_refused()
    {
        var json = JsonSerializer.Serialize(Task(), Wire).TrimEnd('}') + ",\"command\":\"format\"}";

        Assert.Null(Check(JsonDocument.Parse(json).RootElement).Task);
    }

    [Fact]
    public void A_value_out_of_range_is_refused_not_replaced()
    {
        var json = JsonSerializer.Serialize(Task(), Wire).Replace("\"ageUnit\":2", "\"ageUnit\":99");

        Assert.Contains("\"ageUnit\":99", json);
        Assert.Null(Check(JsonDocument.Parse(json).RootElement).Task);
    }

    [Theory]
    [InlineData(",\"filter\":0")]
    [InlineData(",\"filter\":3,\"sizeBytes\":1048576")]
    [InlineData(",\"filter\":99")]
    [InlineData(",\"sizeBytes\":5")]
    public void A_payload_in_the_old_single_filter_format_is_refused_not_converted(string legacy)
    {
        // Converting it would turn a missing condition into "every file": the worker deletes as administrator.
        var json = JsonSerializer.Serialize(Task(), Wire).TrimEnd('}') + legacy + "}";

        var check = Check(JsonDocument.Parse(json).RootElement);

        Assert.Null(check.Task);
        Assert.Equal("CleanupTargetFailed", check.ReasonKey);
    }

    [Fact]
    public void Every_condition_survives_the_trip_to_the_worker()
    {
        var task = Task();
        task.AgeValue = 7;
        task.NamePatterns = "*.log";
        task.LargerThanBytes = 10;
        task.SmallerThanBytes = 1000;

        var accepted = Check(task).Task;

        Assert.NotNull(accepted);
        Assert.Equal(7, accepted!.AgeValue);
        Assert.Equal("*.log", accepted.NamePatterns);
        Assert.Equal(10L, accepted.LargerThanBytes);
        Assert.Equal(1000L, accepted.SmallerThanBytes);
    }

    [Fact]
    public void A_payload_over_the_size_limit_is_refused()
    {
        var task = Task();
        task.Name = new string('x', CustomTaskWorker.MaxPayloadBytes);

        Assert.True(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(task, Wire)) > CustomTaskWorker.MaxPayloadBytes);
        Assert.Null(Check(task).Task);
    }

    [Theory]
    [InlineData("\"just-an-id\"")]
    [InlineData("[]")]
    [InlineData("null")]
    public void A_payload_that_is_not_a_task_object_is_refused(string json) =>
        Assert.Null(Check(JsonDocument.Parse(json).RootElement).Task);
}
