using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Знімок налаштувань строків на запуск джоби: ланцюжки кроків за видами, вимкнені види й ознака помилки налаштування (<c>bad_setting</c>).</summary>
public sealed record ControlConfig(
    IReadOnlyDictionary<string, IReadOnlyList<ChainStep>> Chains, IReadOnlyList<ChainStep> Reservation, IReadOnlySet<string> DisabledKinds, bool BadSetting,
    int MaxThreshold, int TaskOnlyThreshold)
{
    public const int MilitaryWindowBack = 7;

    public IReadOnlyList<ChainStep> ChainOf(string kind) => kind is DeadlineKinds.Reservation or DeadlineKinds.Deferral ? Reservation : Chains.GetValueOrDefault(kind) ?? [];

    public static async Task<ControlConfig> Load(ISettings settings, CancellationToken ct)
    {
        var bad = false;
        var global = ThresholdParser.Parse(await settings.Get(HrControlSettings.Thresholds, HrControlSettings.DefaultThresholds, ct), ThresholdParser.DefaultThresholds);
        bad |= !global.Valid;
        var disabled = (await settings.Get(HrControlSettings.DisabledKinds, "", ct)).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var chains = new Dictionary<string, IReadOnlyList<ChainStep>>();
        foreach (var kind in TermEndKinds.All)
        {
            var own = await settings.Get(HrControlSettings.ThresholdsFor(kind), "", ct);
            var thresholds = string.IsNullOrWhiteSpace(own) ? global : ThresholdParser.Parse(own, global.Values);
            bad |= !thresholds.Valid;
            var text = await settings.Get(HrControlSettings.AudiencesFor(kind), "", ct);
            var audiences = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(a => a is DeadlineAudiences.Hr or DeadlineAudiences.Manager or DeadlineAudiences.Cnb).Distinct().ToList();
            if (audiences.Count == 0) audiences = [.. HrControlSettings.DefaultAudiences(kind)];
            chains[kind] = thresholds.Values.Select(t => new ChainStep(t, audiences)).ToList();
        }
        var reservation = ReservationChain.Parse(await settings.Get(HrControlSettings.ReservationSteps, HrControlSettings.DefaultReservationSteps, ct));
        bad |= !reservation.Valid;
        var max = Math.Max(Math.Max(chains.Values.SelectMany(c => c).Select(s => s.Threshold).DefaultIfEmpty(0).Max(), reservation.Steps.Select(s => s.Threshold).DefaultIfEmpty(0).Max()),
            ThresholdParser.DefaultThresholds[0]);
        return new ControlConfig(chains, reservation.Steps, disabled, bad, max, ThresholdParser.DefaultThresholds[0]);
    }
}
