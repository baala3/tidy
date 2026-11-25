using Tidy.Core.Licensing;
using Tidy.Core.Settings;

namespace Tidy.Core.Tests;

public sealed class TrialTests
{
    private static readonly DateTime Started = new(2026, 11, 25, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void AWeekOfProStartsRightAway()
    {
        Assert.True(Trial.IsActive(Started, Started));
        Assert.Equal(7, Trial.DaysLeft(Started, Started));
        Assert.Equal(7, Trial.DaysLeft(Started, Started.AddHours(1)));
        Assert.Equal(6, Trial.DaysLeft(Started, Started.AddDays(1)));
    }

    [Fact]
    public void TheLastDayCountsAsOne()
    {
        Assert.True(Trial.IsActive(Started, Started.AddDays(7).AddMinutes(-1)));
        Assert.Equal(1, Trial.DaysLeft(Started, Started.AddDays(7).AddMinutes(-1)));
    }

    [Fact]
    public void ItEndsAfterSevenDays()
    {
        Assert.Equal(Started.AddDays(7), Trial.EndsUtc(Started));
        Assert.False(Trial.IsActive(Started, Started.AddDays(7)));
        Assert.False(Trial.IsActive(Started, Started.AddYears(1)));
        Assert.Equal(0, Trial.DaysLeft(Started, Started.AddDays(7)));
    }

    [Fact]
    public void SettingTheClockBackEndsItInsteadOfStretchingIt()
    {
        Assert.False(Trial.IsActive(Started, Started.AddDays(-1).AddSeconds(-1)));
        Assert.Equal(0, Trial.DaysLeft(Started, Started.AddDays(-30)));
    }

    [Fact]
    public void ASmallClockCorrectionKeepsIt()
    {
        Assert.True(Trial.IsActive(Started, Started.AddMinutes(-10)));
        Assert.Equal(7, Trial.DaysLeft(Started, Started.AddHours(-20)));
    }

    [Fact]
    public void NoStartDateMeansNoTrial()
    {
        Assert.False(Trial.IsActive(null, Started));
        Assert.Equal(0, Trial.DaysLeft(null, Started));
    }

    [Fact]
    public void TheStartDateSurvivesSettingsSaveAndLoad()
    {
        var folder = Directory.CreateTempSubdirectory("tidy-trial-").FullName;
        try
        {
            new AppSettings { TrialStartedUtc = Started }.Save(folder);
            var loaded = AppSettings.Load(folder).TrialStartedUtc;
            Assert.Equal(Started, loaded);
            Assert.Equal(DateTimeKind.Utc, loaded!.Value.Kind);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WhenItEndsTheScheduleStopsLikeRemovingAKey()
    {
        var settings = new AppSettings { AutoClean = CleanSchedule.Weekly, TrialStartedUtc = Started };
        Assert.False(Entitlements.Enforce(settings, Trial.IsActive(settings.TrialStartedUtc, Started.AddDays(3))));
        Assert.True(Entitlements.Enforce(settings, Trial.IsActive(settings.TrialStartedUtc, Started.AddDays(8))));
        Assert.Equal(CleanSchedule.Off, settings.AutoClean);
        Assert.True(settings.AutoCleanStoppedWithoutPro);
    }
}
