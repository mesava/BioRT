using System.Text.Json;
using System.Text.Json.Serialization;
using BioRT.Core.DVH;
using BioRT.Core.Models;
using BioRT.IO.Dicom;
using FellowOakDicom;

namespace BioRT.HfcSynthetic;

/// <summary>Closed synthetic test corpus. No API accepts patient data or caller-defined DTOs.</summary>
public static class SyntheticDvhExport
{
    private const string Frame = "2.25.74001";
    private const string OtherFrame = "2.25.74002";
    private const string Name = "SYNTHETIC_ROI";
    private const int Number = 7;

    private sealed record Context(string ContractVersion, string DataClass, string Producer,
        string ConstraintId, string EndpointId, Roi Roi, Geometry Geometry,
        Measurement Measurement, Treatment Treatment);
    private sealed record Roi(int? Number, string? Name, string? ReportingContour,
        string? VolumeBasis, string? SourceModelContour, bool DefinitionReviewed);
    private sealed record Geometry(string? RtdoseFrameOfReferenceUid, string? RtstructFrameOfReferenceUid,
        string FrameMatchQa, string MaskQa, string Registration);
    private sealed record Metric(string Kind,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? XGy = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CustomLabel = null);
    private sealed record Histogram(string Curve, string VolumeNormalization, double? DoseBinWidthGy,
        string Interpolation, string MaxDefinition, bool MaxDefinitionReviewed, double? SampledVolumeCc);
    private sealed record Measurement(Metric Metric, string Unit, string DoseBasis,
        string ThresholdSide, Histogram Dvh);
    private sealed record Target(string TargetId, double PhysicalTotalDoseGy);
    private sealed record Treatment(int? Fractions, string? Technique, string PriorRadiotherapy,
        string? Population, bool PopulationReviewed, string FractionDeliveryPattern,
        Target[] PrescriptionTargets, string? SelectedPrescriptionTargetId, int? PhaseCount,
        string SimultaneousPhaseDoseSum, string InterCourseAccumulation);

    private static Geometry VerifyFrame(string? roiFrame)
    {
        var dose = new DicomDataset();
        dose.Add(DicomTag.SOPClassUID, DicomUID.RTDoseStorage);
        dose.Add(DicomTag.SOPInstanceUID, "2.25.74003");
        dose.Add(DicomTag.FrameOfReferenceUID, Frame);
        var roi = new DicomDataset();
        roi.Add(DicomTag.ROINumber, Number);
        roi.Add(DicomTag.ROIName, Name);
        if (roiFrame != null) roi.Add(DicomTag.ReferencedFrameOfReferenceUID, roiFrame);
        var structure = new DicomDataset();
        structure.Add(DicomTag.SOPClassUID, DicomUID.RTStructureSetStorage);
        structure.Add(DicomTag.SOPInstanceUID, "2.25.74004");
        structure.Add(new DicomSequence(DicomTag.StructureSetROISequence, roi));

        // Read the individual ROI reference, not a guessed RTSTRUCT top-level UID.
        string? reference = roi.GetSingleValueOrDefault(DicomTag.ReferencedFrameOfReferenceUID, "");
        if (string.IsNullOrWhiteSpace(reference)) reference = null;
        string uid = dose.GetSingleValue<string>(DicomTag.FrameOfReferenceUID);
        try
        {
            DicomFrameOfReferenceGuard.Validate(new DicomFile(dose), new DicomFile(structure));
        }
        catch (InvalidOperationException) when (reference != uid)
        {
            return new(uid, reference, reference == null ? "unknown" : "fail", "unknown",
                reference == null ? "unknown" : "unregistered");
        }
        if (reference != uid) throw new InvalidOperationException("Unexpected FoR guard acceptance.");
        return new(uid, reference, "pass", "unknown", "same-frame");
    }

    private static Histogram Sample()
    {
        const double bin = 0.1;
        var grid = new DoseVolume
        {
            Dose = new double[,,] { { { 10, 15 }, { 20, 25 } }, { { 30, 35 }, { 80, 90 } } },
            SpacingX = 5, SpacingY = 5, SpacingZ = 5, ZPositions = [0, 5]
        };
        var mask = new StructureMask
        {
            Name = Name,
            Mask = new bool[,,] { { { true, true }, { true, true } }, { { true, true }, { false, false } } }
        };
        // Only this uniform binary phantom. No contour rasterisation or irregular slice inference.
        int count = mask.Mask.Cast<bool>().Count(v => v);
        double cc = count * grid.SpacingX * grid.SpacingY * grid.SpacingZ / 1000;
        var result = DVHCalculator.Calculate(mask, grid, bin)
            ?? throw new InvalidOperationException("Empty synthetic mask.");
        var h = new StructureDVH { Name = result.StructureName, Dose = result.DoseBins,
            Volume = result.VolumeBins, MeanDose = result.MeanDose, MaxDose = result.MaxDose };
        // Independent phantom invariants, including an off-bin Vx and an excluded hot voxel.
        if (cc != 0.75 || grid.ZPositions[1] - grid.ZPositions[0] != grid.SpacingZ ||
            h.Name != Name || h.Dose[1] - h.Dose[0] != bin || h.Volume[0] != 100 ||
            DoseMetricCalculator.Dmax(h) != 35 || DoseMetricCalculator.Dmean(h) != 22.5 ||
            Math.Abs(DoseMetricCalculator.VxxGyPercent(h, 20.05) - 350.0 / 6) > 1e-8 ||
            Math.Abs(DoseMetricCalculator.Dcc(h, 0.5, cc) - 15.1) > 1e-8)
            throw new InvalidOperationException("Synthetic DVH conventions changed.");
        return new("cumulative", "relative-percent", bin, "linear", "sampled-voxel-maximum", false, cc);
    }

    public static string Export()
    {
        var geometry = VerifyFrame(Frame);
        var h = Sample();
        geometry = geometry with { MaskQa = "pass" }; // Only the hand-built phantom checked above.
        var lung = new Context("hfc-dvh-context/0.1.0", "synthetic", "BioRT",
            "hytec-lung-rilt-v20-10to15pct", "lung-symptomatic-rilt",
            new(Number, Name, "both-lungs-minus-gtv-igtv", "bilateral-lungs-minus-gtv-or-igtv", null, true),
            geometry, new(new("Vx", 20), "%", "physical-total-gy", "at-or-above", h),
            new(5, "lung SBRT", "none", "small-peripheral-lung-sbrt", true, "other",
                [], null, 1, "not-applicable", "none"));
        var unavailable = new Histogram("unknown", "unknown", null, "unknown", "unknown", false, null);
        Context WithoutAlignment(string? frame) => lung with
        {
            Geometry = VerifyFrame(frame),
            Measurement = lung.Measurement with { Dvh = unavailable }
        };
        var cases = new Dictionary<string, Context>
        {
            ["lung-v20"] = lung,
            ["missing-roi-review"] = lung with { Roi = new(Number, Name, null, null, null, false) },
            ["missing-frame"] = WithoutAlignment(null),
            ["frame-mismatch"] = WithoutAlignment(OtherFrame),
            ["unknown-course"] = lung with
            {
                Measurement = lung.Measurement with { DoseBasis = "unknown" },
                Treatment = new(null, null, "unknown", null, false, "unknown", [], null, null, "unknown", "unverified")
            },
            ["two-phases"] = lung with
            {
                Treatment = lung.Treatment with { PhaseCount = 2, SimultaneousPhaseDoseSum = "unknown" }
            },
            ["optic-dmax"] = lung with
            {
                ConstraintId = "hytec-optic-dmax-1fx-10gy", EndpointId = "optic-pathway-radiation-neuropathy",
                Roi = new(Number, Name, "optic-nerve-or-chiasm", null, null, true),
                Measurement = new(new("Dmax"), "Gy", "physical-total-gy", "not-applicable", h with { Interpolation = "none" }),
                Treatment = lung.Treatment with { Fractions = 1, Technique = "SRS", Population = "lesions-near-optic-pathways" }
            },
            ["vessel-dcc"] = lung with
            {
                ConstraintId = "hytec-major-vessel-d0p5cc-5fx-20gy", EndpointId = "major-vessel-grade3plus-bleeding",
                Roi = new(Number, Name, "carotid-major-vessel", null, null, true),
                Measurement = new(new("D0.5cc"), "Gy", "physical-total-gy", "not-applicable", h with { Interpolation = "step" }),
                Treatment = new(5, "head-and-neck SBRT reirradiation", "yes", "head-neck-reirradiation",
                    true, "nonconsecutive", [], null, 1, "not-applicable", "none")
            },
            ["unselected-rx"] = lung with
            {
                ConstraintId = "hytec-prostate-sbrt-bladder-vrx-5to10cc",
                EndpointId = "bladder-prostate-sbrt-late-urinary-toxicity",
                Roi = new(Number, Name, "bladder-source-defined", null, null, true),
                Measurement = new(new("custom", CustomLabel: "V(Rx dose)"), "cc", "physical-total-gy", "at-or-above", h),
                Treatment = new(5, "prostate SBRT", "none", "prostate-sbrt", true, "other",
                    [new("A", 35), new("B", 40)], null, 1, "not-applicable", "none")
            }
        };
        return JsonSerializer.Serialize(cases, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
        });
    }
}
