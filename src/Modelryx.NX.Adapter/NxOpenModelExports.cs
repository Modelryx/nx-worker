#if MODELRYX_NXOPEN
using NXOpen;
using Modelryx.NX.Automation;
using Modelryx.NX.Core;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private static string ExportStep(NxAdapterPaths paths, CancellationToken cancellationToken,
        string? referenceSetName = null, bool allowAssemblyBodies = false, bool exportAssembly = false, string? arrangement = null)
    {
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "model.step");
        var temporary = Path.Combine(paths.OutputDirectory, $"model.{Guid.NewGuid():N}.tmp.step");
        Session? session = null;
        BasePart? openedPart = null;
        PartLoadStatus? loadStatus = null;
        LoadOptions.LoadComponents? previousComponentsToLoad = null;
        StepCreator? creator = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = Session.GetSession();
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            previousComponentsToLoad = session.Parts.LoadOptions.ComponentsToLoad;
            session.Parts.LoadOptions.ComponentsToLoad = exportAssembly ? LoadOptions.LoadComponents.All : LoadOptions.LoadComponents.None;
            openedPart = session.Parts.OpenBaseDisplay(paths.Root, out loadStatus);
            if (openedPart is not Part part || (!exportAssembly && !allowAssemblyBodies && part.ComponentAssembly.RootComponent is not null))
                throw new NotSupportedException("STEP export is currently qualified for simple parts only.");
            if (exportAssembly && loadStatus.NumberUnloadedParts > 0)
                throw new NotSupportedException("Whole-assembly STEP export requires all requested components to load.");
            ValidateLoadedParts(session, paths.Workspace);
            if (exportAssembly) ApplyArrangement(part, arrangement);
            if (!exportAssembly && part.Bodies.ToArray().Length == 0)
                throw new NotSupportedException("STEP export requires at least one solid or sheet body; the native part contains no body geometry.");
            NXObject[]? selectedBodies = allowAssemblyBodies ? part.Bodies.ToArray() : null;
            if (referenceSetName is not null && !string.Equals(referenceSetName, "Entire Part", StringComparison.OrdinalIgnoreCase))
            {
                var referenceSet = part.GetAllReferenceSets().SingleOrDefault(set => set.Name.Equals(referenceSetName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new NotSupportedException($"Component reference set '{referenceSetName}' was not found in '{Path.GetFileName(paths.Root)}'.");
                selectedBodies = referenceSet.AskAllDirectMembers().Where(item => item is Body ||
                    exportAssembly && item is NXOpen.Assemblies.Component).ToArray();
                if (selectedBodies.Length == 0)
                    throw new NotSupportedException($"Component reference set '{referenceSetName}' has no directly selected bodies in '{Path.GetFileName(paths.Root)}'.");
            }

            creator = session.DexManager.CreateStepCreator();
            creator.ExportAs = StepCreator.ExportAsOption.Ap242;
            creator.ExportFrom = StepCreator.ExportFromOption.DisplayPart;
            creator.ExportSolidsAndSurfacesAs = StepCreator.ExportSolidsAndSurfacesAsOption.Precise;
            creator.ExportExtRef = false;
            creator.ColorAndLayers = true;
            creator.UserDefinedAttributes = true;
            creator.ValidationProperties = true;
            creator.GeometricValidationProperties = true;
            creator.FileSaveFlag = false;
            creator.ProcessHoldFlag = true;
            creator.LayerMask = "1-256";
            creator.InputFile = paths.Root;
            creator.OutputFile = temporary;
            creator.ObjectTypes.Solids = true;
            creator.ObjectTypes.Surfaces = true;
            creator.ObjectTypes.Structures = exportAssembly;
            creator.ObjectTypes.Curves = false;
            creator.ObjectTypes.Csys = false;
            if (selectedBodies is not null)
            {
                creator.ExportSelectionBlock.SelectionScope = ObjectSelector.Scope.SelectedObjects;
                creator.ExportSelectionBlock.SelectionComp.Add(selectedBodies.Cast<NXObject>().ToArray());
            }
            creator.Commit();
            cancellationToken.ThrowIfCancellationRequested();

            NxDerivedArtifactValidator.ValidateStep(temporary);
            File.Move(temporary, output, true);
            return output;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            throw new NxExportException("NX_STEP_EXPORT_FAILED", error.Message, error);
        }
        finally
        {
            try
            {
                creator?.Destroy();
            }
            finally
            {
                try
                {
                    loadStatus?.Dispose();
                    if (openedPart is not null)
                        openedPart.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null);
                }
                finally
                {
                    if (session is not null && previousComponentsToLoad.HasValue)
                        session.Parts.LoadOptions.ComponentsToLoad = previousComponentsToLoad.Value;
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
        }
    }

    private static string ExportGlb(NxAdapterPaths paths, CancellationToken cancellationToken, string? referenceSet = null)
    {
        Directory.CreateDirectory(paths.OutputDirectory);
        var output = Path.Combine(paths.OutputDirectory, "model.glb");
        var temporary = Path.Combine(paths.OutputDirectory, $"model.{Guid.NewGuid():N}.tmp.glb");
        Session? session = null;
        BasePart? openedPart = null;
        PartLoadStatus? loadStatus = null;
        ExtendedRealityFileCreator? creator = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = Session.GetSession();
            using var packageLoad = new NxPackageLoadScope(session, paths.Workspace);
            openedPart = session.Parts.OpenBaseDisplay(paths.Root, out loadStatus);
            if (openedPart is not Part part || part.ComponentAssembly.RootComponent is not null)
                throw new NotSupportedException("Direct GLB export is currently qualified for simple parts only.");
            if (part.Bodies.ToArray().Length == 0 && string.Equals(
                    Environment.GetEnvironmentVariable("MODELRYX_NX_REFERENCE_GEOMETRY_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
            {
                ExportReferenceGeometry(part, temporary, referenceSet, cancellationToken);
                NxDerivedArtifactValidator.ValidateGlb(temporary);
                File.Move(temporary, output, true);
                return output;
            }
            if (!session.LicenseManager.CheckPresence("nx_xr"))
                throw new NotSupportedException("The NX Extended Reality license feature nx_xr is unavailable.");
            if (!string.IsNullOrEmpty(referenceSet))
                throw new NotSupportedException("Direct GLB for selected reference sets is unqualified; use STEP conversion.");
            creator = session.DexManager.CreateExtendedRealityFileCreator();
            creator.Format = ExtendedRealityFileCreator.OutputFormat.Glb;
            creator.ExportEntity = ExtendedRealityFileCreator.ObjectToExport.EntirePart;
            creator.ExportPositionType = ExtendedRealityFileCreator.ExportedPositionCSYS.Absolute;
            creator.FileLocation = temporary;
            creator.Commit();
            cancellationToken.ThrowIfCancellationRequested();
            NxDerivedArtifactValidator.ValidateGlb(temporary);
            File.Move(temporary, output, true);
            return output;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            throw new NxExportException("NX_GLB_EXPORT_FAILED", error.Message, error);
        }
        finally
        {
            try { creator?.Destroy(); }
            finally
            {
                loadStatus?.Dispose();
                if (openedPart is not null)
                    openedPart.Close(BasePart.CloseWholeTree.True, BasePart.CloseModified.CloseModified, null);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
#endif
