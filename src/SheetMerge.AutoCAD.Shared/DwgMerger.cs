using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using SheetMerge.Core;

namespace SheetMerge.AutoCAD.Shared
{
    internal class ExtentInfo
    {
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        public bool Has;
        public int EntityCount;

        public double Width { get { return Has ? MaxX - MinX : 0; } }
        public double Height { get { return Has ? MaxY - MinY : 0; } }

        public void Add(double x, double y, double z)
        {
            if (!Has)
            {
                MinX = MaxX = x; MinY = MaxY = y; MinZ = MaxZ = z; Has = true;
            }
            else
            {
                if (x < MinX) MinX = x;
                if (y < MinY) MinY = y;
                if (z < MinZ) MinZ = z;
                if (x > MaxX) MaxX = x;
                if (y > MaxY) MaxY = y;
                if (z > MaxZ) MaxZ = z;
            }
        }
    }

    internal class SheetInventory
    {
        public List<string> Layers = new List<string>();
        public List<string> Fonts = new List<string>();
        public List<string> ImagePaths = new List<string>();
        public List<string> XrefBlocks = new List<string>();
        public List<string> LayoutNames = new List<string>();
        public ExtentInfo ModelExtents = new ExtentInfo();
        public string ExtentsError;
        public string ContentBlockName = "*Model_Space";
        public string ContentSource = "model";
        public int PaperEntityCount;
        public List<string> ModelEntityTypeNames = new List<string>();
        public List<string> MeasuredTypeNames = new List<string>();
        public Dictionary<string, string> XrefFilePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string SidecarDwgPath;
    }

    /// <summary>
    /// Merges per-sheet DWGs into the host drawing opened by accoreconsole.
    ///
    /// Design notes (fidelity rules from the product specification):
    ///  * The host drawing is a copy of the first exported sheet, so its layers, styles,
    ///    blocks and page is untouched Revit output — the merger adds no layers of its own.
    ///  * Same-named layers/styles from later sheets are ignored (the first definition wins,
    ///    which is identical because every sheet uses the same Revit export setup).
    ///  * Clashing block definitions are *renamed* (DuplicateRecordCloning.MangleName),
    ///    never overwritten, so earlier tiles keep referencing their original blocks.
    ///  * Tiles are translated so their lower-left corner sits at the arranged origin
    ///    (first tile at 0,0) and optionally scaled for Real-size mode.
    ///  * Every sheet runs in its own try/catch + transaction: one bad sheet cannot
    ///    roll back or corrupt the sheets that already merged.
    /// </summary>
    public class DwgMerger
    {
        private Document _doc;
        private Database _target;
        private MergeManifest _manifest;
        private MergeResult _result;
        private readonly Dictionary<int, SheetInventory> _inventories = new Dictionary<int, SheetInventory>();
        private readonly Dictionary<int, SheetMergeOutcome> _outcomes = new Dictionary<int, SheetMergeOutcome>();
        private readonly Dictionary<int, ExtentInfo> _extents = new Dictionary<int, ExtentInfo>();
        private readonly Dictionary<int, TilePlacement> _placements = new Dictionary<int, TilePlacement>();
        private HashSet<string> _assignedLayoutNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _hostIndex = -1;
        private bool _hostLayoutHandled;
        private bool _anyLayout;
        private bool _anyModel;
        private bool _sawXref;

        public void Run(Document doc, string manifestPath, MergeResult result)
        {
            _doc = doc;
            _target = doc.Database;
            _result = result;

            _manifest = JsonStore.Load<MergeManifest>(manifestPath, delegate { return null; });
            if (_manifest == null)
            {
                result.Success = false;
                result.Message = "The merge manifest ('" + manifestPath + "') could not be read.";
                return;
            }
            if (_manifest.Sheets == null || _manifest.Sheets.Count == 0)
            {
                result.Success = false;
                result.Message = "The merge manifest contains no sheets.";
                return;
            }

            Log.Info("DwgMerger: merging " + _manifest.Sheets.Count + " sheet(s) into '" + _manifest.OutputPath + "' (" + _manifest.OutputDwgVersion + ")");

            try { _target.Insunits = UnitsValue.Millimeters; } catch { }

            PassOneMeasureTiles();
            if (_placements.Count == 0)
            {
                result.Success = false;
                result.Message = "No sheet DWGs could be read (missing files or empty model space). See per-sheet errors.";
                FinishResult();
                return;
            }

            PrepareTarget();
            PassTwoMergeSheets();
            CleanupTargetLayouts();
            CopyImagesAndCheckFonts();
            VerifyLayersAndAudit();
            SaveOutput();
            FinishResult();
        }

        // ---------------------------------------------------------------- pass 1

        private void PassOneMeasureTiles()
        {
            List<SheetManifestEntry> okEntries = new List<SheetManifestEntry>();
            List<TileSize> okSizes = new List<TileSize>();

            for (int i = 0; i < _manifest.Sheets.Count; i++)
            {
                SheetManifestEntry entry = _manifest.Sheets[i];
                SheetMergeOutcome outcome = OutcomeFor(entry);
                if (entry == null) continue;

                if (entry.IncludeLayout) _anyLayout = true;
                if (entry.IncludeModelSpace) _anyModel = true;

                if (string.IsNullOrEmpty(entry.SourceDwgPath) || !File.Exists(entry.SourceDwgPath))
                {
                    outcome.Error = "Exported DWG is missing ('" + entry.SourceDwgPath + "').";
                    continue;
                }
                outcome.Exported = true;

                SheetInventory inventory = null;
                try
                {
                    using (Database src = OpenReadOnly(entry.SourceDwgPath))
                    {
                        inventory = CollectInventory(src);
                    }
                }
                catch (Exception ex)
                {
                    outcome.Error = "Could not read exported DWG: " + ex.Message;
                    Log.Error("DwgMerger: pass1 read failed for sheet " + entry.SheetNumber + ".", ex);
                    continue;
                }

                if (!inventory.ModelExtents.Has && entry.IncludeModelSpace)
                {
                    try
                    {
                        using (Database src = OpenReadOnly(entry.SourceDwgPath))
                        {
                            ExtentInfo hostMeasured = MeasureViaHostClone(src, inventory.ContentBlockName, inventory);
                            if (hostMeasured.Has)
                            {
                                inventory.ModelExtents = hostMeasured;
                                inventory.ContentSource = inventory.ContentSource + "+hostclone";
                            }
                        }
                    }
                    catch (Exception ex) { Log.Warn("DwgMerger: host-clone measurement failed for sheet " + entry.SheetNumber + " (non-fatal): " + ex.Message); }
                }

                if (!inventory.ModelExtents.Has && entry.IncludeModelSpace && inventory.XrefFilePaths != null && inventory.XrefFilePaths.Count > 0)
                {
                    foreach (KeyValuePair<string, string> xrefEntry in inventory.XrefFilePaths)
                    {
                        if (inventory.ModelExtents.Has) break;
                        string sidecarPath = xrefEntry.Value;
                        if (string.IsNullOrEmpty(sidecarPath) || !File.Exists(sidecarPath)) continue;
                        try
                        {
                            using (Database sideDb = OpenReadOnly(sidecarPath))
                            using (Transaction sideTr = StartTx(sideDb))
                            {
                                ObjectId sideModelId = ModelSpaceId(sideTr, sideDb);
                                BlockTableRecord sideModel = sideTr.GetObject(sideModelId, OpenMode.ForRead) as BlockTableRecord;
                                ExtentInfo sideExtents = new ExtentInfo();
                                int sideEntities = 0;
                                if (sideModel != null)
                                {
                                    foreach (ObjectId sid in sideModel)
                                    {
                                        Entity se = null;
                                        try { se = sideTr.GetObject(sid, OpenMode.ForRead) as Entity; } catch { }
                                        if (se == null) continue;
                                        sideEntities++;
                                        ExtentInfo m = MeasureEntity(sideTr, se, 0, inventory);
                                        if (m.Has)
                                        {
                                            sideExtents.Add(m.MinX, m.MinY, m.MinZ);
                                            sideExtents.Add(m.MaxX, m.MaxY, m.MaxZ);
                                        }
                                    }
                                }
                                Log.Info("DwgMerger: sidecar measure for sheet " + entry.SheetNumber + " block '" + xrefEntry.Key + "': entities=" + sideEntities + " has=" + sideExtents.Has + (sideExtents.Has ? " size=" + sideExtents.Width + "x" + sideExtents.Height : string.Empty));
                                if (sideExtents.Has)
                                {
                                    inventory.ModelExtents = sideExtents;
                                    inventory.ContentBlockName = "*Model_Space";
                                    inventory.ContentSource = "xref:" + xrefEntry.Key;
                                    inventory.SidecarDwgPath = sidecarPath;
                                }
                                sideTr.Commit();
                            }
                        }
                        catch (Exception ex) { Log.Warn("DwgMerger: sidecar measurement failed for sheet " + entry.SheetNumber + " (non-fatal): " + ex.Message); }
                    }
                }

                if (!inventory.ModelExtents.Has && entry.IncludeModelSpace)
                {
                    try
                    {
                        using (Database src2 = OpenReadOnly(entry.SourceDwgPath))
                        using (Transaction tr2 = StartTx(src2))
                        {
                            DiscoverBlockContent(src2, tr2, inventory);
                            tr2.Commit();
                        }
                    }
                    catch (Exception ex) { Log.Warn("DwgMerger: block content discovery failed for sheet " + entry.SheetNumber + " (non-fatal): " + ex.Message); }
                }

                _inventories[entry.Index] = inventory;
                Log.Info("DwgMerger: sheet " + entry.SheetNumber + " inventory: modelEntities=" + inventory.ModelExtents.EntityCount
                    + " types=[" + string.Join(", ", inventory.ModelEntityTypeNames.ToArray()) + "]"
                    + " nestedTypes=[" + string.Join(", ", inventory.MeasuredTypeNames.ToArray()) + "]"
                    + " paperEntities=" + inventory.PaperEntityCount
                    + " contentSource=" + inventory.ContentSource + " block=" + inventory.ContentBlockName
                    + " extentsHas=" + inventory.ModelExtents.Has
                    + (string.IsNullOrEmpty(inventory.ExtentsError) ? string.Empty : " extentsError=" + inventory.ExtentsError));
                _extents[entry.Index] = inventory.ModelExtents;

                if (inventory.XrefBlocks.Count > 0)
                {
                    _sawXref = true;
                    outcome.Warnings.Add("This sheet's DWG contains external reference block(s) (" + string.Join(", ", inventory.XrefBlocks.ToArray()) + "). They are bound during the merge when possible; check the result in AutoCAD.");
                }
                if (entry.OtherViewportScales != null && entry.OtherViewportScales.Count > 0)
                {
                    outcome.Warnings.Add("Viewports at other scales keep their relative size; only the main viewport (1:" + entry.MainViewportScale + ") is at 1:1 in the merged file.");
                }
                if (!inventory.ModelExtents.Has && entry.IncludeModelSpace)
                {
                    outcome.Error = "Exported DWG has no model space content to merge (" + (inventory.ModelExtents.EntityCount == 1 ? "1 model entity found" : inventory.ModelExtents.EntityCount + " model entities found")
                        + (string.IsNullOrEmpty(inventory.ExtentsError) ? string.Empty : "; extents could not be read: " + inventory.ExtentsError) + ").";
                    continue;
                }
                if (Math.Abs(inventory.ModelExtents.MinX) > 1e7 || Math.Abs(inventory.ModelExtents.MinY) > 1e7)
                {
                    outcome.Warnings.Add("Very large drawing coordinates were detected; this tile was moved near the origin (0,0) so it stays easy to find and plot.");
                }

                double factor = entry.ScaleFactor > 0 ? entry.ScaleFactor : 1.0;
                okEntries.Add(entry);
                okSizes.Add(new TileSize(inventory.ModelExtents.Width * factor, inventory.ModelExtents.Height * factor));
            }

            List<TilePlacement> placements = ArrangementEngine.Arrange(
                okSizes, _manifest.Arrangement, _manifest.GapMm, _manifest.GapIsAuto, _manifest.ItemsPerRow);
            for (int i = 0; i < okEntries.Count; i++)
            {
                _placements[okEntries[i].Index] = placements[i];
                if (_hostIndex < 0) _hostIndex = okEntries[i].Index;
            }
        }

        // ---------------------------------------------------------------- prepare

        private void PrepareTarget()
        {
            // Seed the used-layout-name set with whatever layouts the host already has.
            List<string> existing = SafeLayoutNames();
            for (int i = 0; i < existing.Count; i++)
            {
                if (!string.Equals(existing[i], "Model", StringComparison.OrdinalIgnoreCase))
                {
                    _assignedLayoutNames.Add(existing[i]);
                }
            }

            if (_anyLayout)
            {
                PrepareHostLayout();
            }
            else
            {
                DeleteAllNonModelLayouts();
            }

            if (!_anyModel)
            {
                DeleteAllModelSpaceEntities();
            }
            // If model space is wanted, the host sheet's own entities are kept and
            // transformed to tile 0 during its pass — everything else is cloned in.
        }

        private void PrepareHostLayout()
        {
            if (_hostIndex < 0) return;
            SheetManifestEntry hostEntry = EntryByIndex(_hostIndex);
            if (hostEntry == null) return;
            SheetInventory hostInventory;
            if (!_inventories.TryGetValue(_hostIndex, out hostInventory) || hostInventory == null) return;
            if (hostInventory.LayoutNames.Count == 0)
            {
                Log.Warn("DwgMerger: host sheet has no layout in its DWG; layouts will be created for every sheet.");
                return;
            }

            string hostLayoutName = hostInventory.LayoutNames[0];
            // Free the host layout's current name, then claim the desired sheet layout name.
            _assignedLayoutNames.Remove(hostLayoutName);
            string desired = string.IsNullOrEmpty(hostEntry.LayoutName) ? hostLayoutName : hostEntry.LayoutName;
            string unique = NameRules.MakeUniqueLayoutName(desired, _assignedLayoutNames);

            try
            {
                ActivateHostDocument();
                ObjectId layoutId = LayoutManager.Current.GetLayoutId(hostLayoutName);
                using (Transaction tr = StartTx(_target))
                {
                    Layout layout = tr.GetObject(layoutId, OpenMode.ForWrite) as Layout;
                    if (layout != null && !string.Equals(layout.LayoutName, unique, StringComparison.Ordinal))
                    {
                        layout.LayoutName = unique;
                    }
                    tr.Commit();
                }
                OutcomeFor(hostEntry).LayoutCreated = true;
                OutcomeFor(hostEntry).LayoutName = unique;
                _hostLayoutHandled = true;

                // Any extra layouts the host sheet brought along are not sheet layouts we
                // manage; they are removed in CleanupTargetLayouts because their names are
                // not in _assignedLayoutNames... except the ones still seeded above. Free them:
                for (int i = 1; i < hostInventory.LayoutNames.Count; i++)
                {
                    _assignedLayoutNames.Remove(hostInventory.LayoutNames[i]);
                }
            }
            catch (Exception ex)
            {
                Log.Error("DwgMerger: could not rename host layout '" + hostLayoutName + "'.", ex);
                _assignedLayoutNames.Add(hostLayoutName);
            }
        }

        // ---------------------------------------------------------------- pass 2

        private void PassTwoMergeSheets()
        {
            for (int i = 0; i < _manifest.Sheets.Count; i++)
            {
                SheetManifestEntry entry = _manifest.Sheets[i];
                if (entry == null) continue;
                SheetMergeOutcome outcome = OutcomeFor(entry);
                if (!_placements.ContainsKey(entry.Index)) continue; // already failed in pass 1

                try
                {
                    if (entry.Index == _hostIndex)
                    {
                        MergeHostSheet(entry, outcome);
                    }
                    else
                    {
                        MergeClonedSheet(entry, outcome);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("DwgMerger: sheet " + entry.SheetNumber + " failed during merge.", ex);
                    outcome.Error = "Merge failed for this sheet: " + ex.Message;
                    outcome.Merged = false;
                }
            }
        }

        private void MergeHostSheet(SheetManifestEntry entry, SheetMergeOutcome outcome)
        {
            TilePlacement placement = _placements[entry.Index];
            ExtentInfo extents = _extents[entry.Index];
            double factor = entry.ScaleFactor > 0 ? entry.ScaleFactor : 1.0;
            Vector3d delta = TileDelta(extents, placement, factor);

            using (Transaction tr = StartTx(_target))
            {
                int transformed = 0;
                if (entry.IncludeModelSpace)
                {
                    ObjectId modelId = ModelSpaceId(tr);
                    transformed = TransformBlockRecordEntities(tr, modelId, factor, delta);
                }
                outcome.ModelObjects = transformed;
                outcome.TileWidthMm = placement.Width;
                outcome.TileHeightMm = placement.Height;
                outcome.TileOriginX = placement.X;
                outcome.TileOriginY = placement.Y;

                if (entry.IncludeLayout && _hostLayoutHandled)
                {
                    AdjustLayoutViewports(tr, entry, factor, delta);
                }
                tr.Commit();
            }
            outcome.Merged = true;
            Log.Info("DwgMerger: host sheet " + entry.SheetNumber + " placed at (" + placement.X + "," + placement.Y + ").");
        }

        private void MergeClonedSheet(SheetManifestEntry entry, SheetMergeOutcome outcome)
        {
            TilePlacement placement = _placements[entry.Index];
            ExtentInfo extents = _extents[entry.Index];
            double factor = entry.ScaleFactor > 0 ? entry.ScaleFactor : 1.0;
            Vector3d delta = TileDelta(extents, placement, factor);
            SheetInventory inventory = _inventories[entry.Index];

            // Create target layouts first (LayoutManager works outside the clone transaction).
            Dictionary<string, ObjectId> createdLayouts = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ObjectId> createdLayoutBtrs = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            if (entry.IncludeLayout)
            {
                for (int li = 0; li < inventory.LayoutNames.Count; li++)
                {
                    string srcName = inventory.LayoutNames[li];
                    string desired = li == 0
                        ? (string.IsNullOrEmpty(entry.LayoutName) ? srcName : entry.LayoutName)
                        : srcName;
                    string unique = NameRules.MakeUniqueLayoutName(desired, _assignedLayoutNames);
                    ObjectId layoutId = CreateLayout(unique);
                    if (!layoutId.IsNull)
                    {
                        createdLayouts[srcName] = layoutId;
                        try
                        {
                            using (Transaction t = StartTx(_target))
                            {
                                Layout layout = t.GetObject(layoutId, OpenMode.ForRead) as Layout;
                                if (layout != null) createdLayoutBtrs[srcName] = layout.BlockTableRecordId;
                                t.Commit();
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("DwgMerger: could not read new layout block for '" + unique + "': " + ex.Message);
                        }
                    }
                }
            }

            using (Database src = OpenReadOnly(entry.SourceDwgPath))
            {
                using (Transaction srcTr = StartTx(src))
                using (Transaction tr = StartTx(_target))
                {
                    CloneStylesAndTables(src, srcTr, tr);

                    ObjectId srcModelId = ModelSpaceId(srcTr, src);
                    if (inventory != null && !string.IsNullOrEmpty(inventory.ContentBlockName)
                        && !string.Equals(inventory.ContentBlockName, "*Model_Space", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            BlockTable srcBlocks = srcTr.GetObject(src.BlockTableId, OpenMode.ForRead) as BlockTable;
                            if (srcBlocks != null && srcBlocks.Has(inventory.ContentBlockName))
                            {
                                srcModelId = srcBlocks[inventory.ContentBlockName];
                            }
                        }
                        catch { }
                    }
                    CloneBlockDefinitions(src, srcTr, tr);

                    int modelCount = 0;
                    if (entry.IncludeModelSpace)
                    {
                        ObjectId dstModelId = ModelSpaceId(tr);
                        HashSet<ObjectId> beforeIds = new HashSet<ObjectId>();
                        try
                        {
                            BlockTableRecord dstModelBefore = tr.GetObject(dstModelId, OpenMode.ForRead) as BlockTableRecord;
                            if (dstModelBefore != null) foreach (ObjectId existingId in dstModelBefore) beforeIds.Add(existingId);
                        }
                        catch { }
                        bool clonedFromSidecar = false;
                        if (inventory != null && !string.IsNullOrEmpty(inventory.SidecarDwgPath) && File.Exists(inventory.SidecarDwgPath))
                        {
                            try
                            {
                                using (Database sideDb = OpenReadOnly(inventory.SidecarDwgPath))
                                using (Transaction sideTr = StartTx(sideDb))
                                {
                                    CloneBlockDefinitions(sideDb, sideTr, tr);
                                    ObjectId sideModelId = ModelSpaceId(sideTr, sideDb);
                                    IdMapping sideMapping = CloneEntities(sideDb, sideTr, tr, sideModelId, dstModelId, true);
                                    clonedFromSidecar = true;
                                    Log.Info("DwgMerger: sheet " + entry.SheetNumber + " model cloned from sidecar '" + inventory.SidecarDwgPath + "'");
                                    sideTr.Commit();
                                }
                            }
                            catch (Exception ex) { Log.Warn("DwgMerger: sidecar model clone failed for sheet " + entry.SheetNumber + " (falling back to sheet DWG): " + ex.Message); }
                        }
                        if (!clonedFromSidecar)
                        {
                            IdMapping mapping = CloneEntities(src, srcTr, tr, srcModelId, dstModelId, true);
                        }
                        modelCount = TransformNewModelEntities(tr, dstModelId, beforeIds, factor, delta, outcome);
                    }
                    outcome.ModelObjects = modelCount;

                    if (entry.IncludeLayout)
                    {
                        CloneLayouts(src, srcTr, tr, entry, inventory, createdLayouts, createdLayoutBtrs, factor, delta, outcome);
                    }

                    tr.Commit();
                    srcTr.Commit();
                }
            }

            outcome.TileWidthMm = placement.Width;
            outcome.TileHeightMm = placement.Height;
            outcome.TileOriginX = placement.X;
            outcome.TileOriginY = placement.Y;
            outcome.Merged = true;
            Log.Info("DwgMerger: merged sheet " + entry.SheetNumber + " at (" + placement.X + "," + placement.Y + "), " + outcome.ModelObjects + " model objects.");
        }

        private void CloneLayouts(
            Database src, Transaction srcTr, Transaction tr,
            SheetManifestEntry entry, SheetInventory inventory,
            Dictionary<string, ObjectId> createdLayouts,
            Dictionary<string, ObjectId> createdLayoutBtrs,
            double factor, Vector3d delta, SheetMergeOutcome outcome)
        {
            List<LayoutInfo> srcLayouts = GetLayouts(src, srcTr);
            for (int i = 0; i < srcLayouts.Count; i++)
            {
                LayoutInfo srcLayout = srcLayouts[i];
                ObjectId dstBtr;
                if (!createdLayoutBtrs.TryGetValue(srcLayout.Name, out dstBtr) || dstBtr.IsNull) continue;

                IdMapping mapping = CloneEntities(src, srcTr, tr, srcLayout.BlockTableRecordId, dstBtr);
                AdjustClonedViewports(tr, mapping, factor, delta, entry.IncludeModelSpace);

                ObjectId dstLayoutId;
                if (createdLayouts.TryGetValue(srcLayout.Name, out dstLayoutId) && !dstLayoutId.IsNull)
                {
                    Layout targetLayout = tr.GetObject(dstLayoutId, OpenMode.ForWrite) as Layout;
                    if (targetLayout != null) CopyPageSetup(srcLayout.Layout, targetLayout);
                }
                if (i == 0)
                {
                    outcome.LayoutCreated = true;
                    string assigned;
                    if (createdLayouts.TryGetValue(srcLayout.Name, out dstLayoutId))
                    {
                        Layout l = tr.GetObject(dstLayoutId, OpenMode.ForRead) as Layout;
                        assigned = l == null ? entry.LayoutName : l.LayoutName;
                        outcome.LayoutName = assigned;
                    }
                }
            }
        }

        // ---------------------------------------------------------------- cloning helpers

        private void CloneStylesAndTables(Database src, Transaction srcTr, Transaction tr)
        {
            CloneMissingRecords(src, srcTr, tr, src.LayerTableId, _target.LayerTableId);
            CloneMissingRecords(src, srcTr, tr, src.LinetypeTableId, _target.LinetypeTableId);
            CloneMissingRecords(src, srcTr, tr, src.TextStyleTableId, _target.TextStyleTableId);
            CloneMissingRecords(src, srcTr, tr, src.DimStyleTableId, _target.DimStyleTableId);
        }

        private void CloneMissingRecords(Database src, Transaction srcTr, Transaction tr, ObjectId srcTableId, ObjectId dstTableId)
        {
            try
            {
                SymbolTable srcTable = srcTr.GetObject(srcTableId, OpenMode.ForRead) as SymbolTable;
                SymbolTable dst = tr.GetObject(dstTableId, OpenMode.ForRead) as SymbolTable;
                if (srcTable == null || dst == null) return;

                List<ObjectId> toClone = new List<ObjectId>();
                foreach (ObjectId id in srcTable)
                {
                    try
                    {
                        SymbolTableRecord record = srcTr.GetObject(id, OpenMode.ForRead) as SymbolTableRecord;
                        if (record == null) continue;
                        if (!dst.Has(record.Name)) toClone.Add(id);
                    }
                    catch { }
                }
                if (toClone.Count == 0) return;
                ObjectIdCollection ids = new ObjectIdCollection();
                for (int i = 0; i < toClone.Count; i++) ids.Add(toClone[i]);
                IdMapping mapping = new IdMapping();
                _target.WblockCloneObjects(ids, dstTableId, mapping, DuplicateRecordCloning.Ignore, true);
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: table clone step failed (continuing): " + ex.Message);
            }
        }

        private void CloneBlockDefinitions(Database src, Transaction srcTr, Transaction tr)
        {
            try
            {
                BlockTable srcTable = srcTr.GetObject(src.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (srcTable == null) return;
                ObjectIdCollection ids = new ObjectIdCollection();
                foreach (ObjectId id in srcTable)
                {
                    try
                    {
                        BlockTableRecord btr = srcTr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null) continue;
                        string name = btr.Name ?? string.Empty;
                        if (IsModelOrPaperBlock(name)) continue;
                        ids.Add(id);
                    }
                    catch { }
                }
                if (ids.Count == 0) return;
                IdMapping mapping = new IdMapping();
                // MangleName: a clashing block from a later sheet is renamed, never
                // substituted for the definition earlier tiles already reference.
                _target.WblockCloneObjects(ids, _target.BlockTableId, mapping, DuplicateRecordCloning.MangleName, true);
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: block definition clone failed (continuing): " + ex.Message);
            }
        }

        private IdMapping CloneEntities(Database src, Transaction srcTr, Transaction tr, ObjectId srcBtrId, ObjectId dstBtrId)
        {
            return CloneEntities(src, srcTr, tr, srcBtrId, dstBtrId, false);
        }

        private IdMapping CloneEntities(Database src, Transaction srcTr, Transaction tr, ObjectId srcBtrId, ObjectId dstBtrId, bool skipViewports)
        {
            IdMapping mapping = new IdMapping();
            if (srcBtrId.IsNull || dstBtrId.IsNull) return mapping;
            BlockTableRecord srcBtr = srcTr.GetObject(srcBtrId, OpenMode.ForRead) as BlockTableRecord;
            if (srcBtr == null) return mapping;
            ObjectIdCollection ids = new ObjectIdCollection();
            foreach (ObjectId id in srcBtr)
            {
                if (skipViewports)
                {
                    try
                    {
                        Entity candidate = srcTr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (candidate is Viewport) continue;
                    }
                    catch { }
                }
                ids.Add(id);
            }
            if (ids.Count == 0) return mapping;
            _target.WblockCloneObjects(ids, dstBtrId, mapping, DuplicateRecordCloning.MangleName, true);
            return mapping;
        }

        /// <summary>
        /// Moves a cloned sheet's model objects into its tile. Uses a before/after
        /// snapshot of model space instead of the clone IdMapping: new entities are
        /// exactly those not present before cloning. (The mapping-based version
        /// silently moved nothing when pair lookup or owner checks failed.)
        /// </summary>
        private int TransformNewModelEntities(Transaction tr, ObjectId dstModelId, HashSet<ObjectId> beforeIds, double factor, Vector3d delta, SheetMergeOutcome outcome)
        {
            int transformed = 0;
            int failures = 0;
            try
            {
                BlockTableRecord dstModel = tr.GetObject(dstModelId, OpenMode.ForRead) as BlockTableRecord;
                if (dstModel == null) return 0;
                List<ObjectId> newIds = new List<ObjectId>();
                foreach (ObjectId id in dstModel)
                {
                    if (beforeIds == null || !beforeIds.Contains(id)) newIds.Add(id);
                }
                for (int i = 0; i < newIds.Count; i++)
                {
                    try
                    {
                        Entity entity = tr.GetObject(newIds[i], OpenMode.ForWrite) as Entity;
                        if (entity == null || entity is Viewport) continue;
                        ApplyTileTransform(entity, factor, delta);
                        transformed++;
                    }
                    catch { failures++; }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: new-entity transform step had trouble: " + ex.Message);
            }
            string sheetLabel = outcome != null ? outcome.SheetNumber : "?";
            Log.Info("DwgMerger: sheet " + sheetLabel + " tile transform: moved=" + transformed + " failures=" + failures + " delta=(" + delta.X + "," + delta.Y + ")");
            if (outcome != null && transformed == 0)
            {
                outcome.Warnings.Add("No model objects could be moved into this sheet's tile; check this sheet's position in AutoCAD.");
            }
            else if (outcome != null && failures > 0)
            {
                outcome.Warnings.Add(failures + " object(s) could not be moved into their tile automatically; check this sheet's position in AutoCAD.");
            }
            return transformed;
        }

        private int TransformClonedEntities(Transaction tr, IdMapping mapping, ObjectId srcBtrId, double factor, Vector3d delta, SheetMergeOutcome outcome)
        {
            int transformed = 0;
            int failures = 0;
            try
            {
                // Transform only clones that now live directly in Model Space. Entities
                // inside cloned block *definitions* live in their own block records and
                // must never be moved — the ownership check guarantees that.
                List<ObjectId> srcIds = new List<ObjectId>();
                foreach (DictionaryEntry entry in mapping)
                {
                    srcIds.Add((ObjectId)entry.Key);
                }
                for (int i = 0; i < srcIds.Count; i++)
                {
                    ObjectId newId;
                    try { newId = PairTargetId(mapping[srcIds[i]]); } catch { continue; }
                    if (newId.IsNull) continue;
                    try
                    {
                        Entity entity = tr.GetObject(newId, OpenMode.ForWrite) as Entity;
                        if (entity == null) continue;
                        if (!IsInModelSpace(tr, entity)) { continue; }
                        ApplyTileTransform(entity, factor, delta);
                        transformed++;
                    }
                    catch { failures++; }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: entity transform step had trouble: " + ex.Message);
            }
            if (failures > 0 && outcome != null)
            {
                outcome.Warnings.Add(failures + " object(s) could not be moved into their tile automatically; check this sheet's position in AutoCAD.");
            }
            return transformed;
        }

        private bool IsInModelSpace(Transaction tr, Entity entity)
        {
            try
            {
                ObjectId modelId = ModelSpaceId(tr);
                return !modelId.IsNull && entity.OwnerId == modelId;
            }
            catch { return true; }
        }

        private int TransformBlockRecordEntities(Transaction tr, ObjectId btrId, double factor, Vector3d delta)
        {
            int count = 0;
            if (btrId.IsNull) return 0;
            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null) return 0;
            List<ObjectId> ids = new List<ObjectId>();
            foreach (ObjectId id in btr) ids.Add(id);
            for (int i = 0; i < ids.Count; i++)
            {
                try
                {
                    Entity entity = tr.GetObject(ids[i], OpenMode.ForWrite) as Entity;
                    if (entity == null) continue;
                    ApplyTileTransform(entity, factor, delta);
                    count++;
                }
                catch { }
            }
            return count;
        }

        private static void ApplyTileTransform(Entity entity, double factor, Vector3d delta)
        {
            if (factor != 1.0 && factor > 0)
            {
                entity.TransformBy(Matrix3d.Scaling(factor, Point3d.Origin));
            }
            if (delta.X != 0 || delta.Y != 0 || delta.Z != 0)
            {
                entity.TransformBy(Matrix3d.Displacement(delta));
            }
        }

        private static Vector3d TileDelta(ExtentInfo extents, TilePlacement placement, double factor)
        {
            double dx = placement.X - extents.MinX * factor;
            double dy = placement.Y - extents.MinY * factor;
            double dz = 0 - extents.MinZ * factor;
            return new Vector3d(dx, dy, dz);
        }

        // ---------------------------------------------------------------- layouts

        private class LayoutInfo
        {
            public string Name;
            public ObjectId LayoutId;
            public ObjectId BlockTableRecordId;
            public Layout Layout;
        }

        private List<LayoutInfo> GetLayouts(Database db, Transaction tr)
        {
            List<LayoutInfo> result = new List<LayoutInfo>();
            try
            {
                DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (nod == null) return result;
                ObjectId layoutsDictId;
                try { layoutsDictId = nod.GetAt("ACDB_LAYOUT"); }
                catch { return result; }
                if (layoutsDictId.IsNull) return result;
                DBDictionary layouts = tr.GetObject(layoutsDictId, OpenMode.ForRead) as DBDictionary;
                if (layouts == null) return result;
                foreach (DictionaryEntry entry in layouts)
                {
                    try
                    {
                        ObjectId layoutId = (ObjectId)entry.Value;
                        Layout layout = tr.GetObject(layoutId, OpenMode.ForRead) as Layout;
                        if (layout == null) continue;
                        if (string.Equals(layout.LayoutName, "Model", StringComparison.OrdinalIgnoreCase)) continue;
                        LayoutInfo info = new LayoutInfo();
                        info.Name = layout.LayoutName;
                        info.LayoutId = layoutId;
                        info.BlockTableRecordId = layout.BlockTableRecordId;
                        info.Layout = layout;
                        result.Add(info);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: layout enumeration failed: " + ex.Message);
            }
            result.Sort(delegate (LayoutInfo a, LayoutInfo b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return result;
        }

        /// <summary>
        /// Best-effort: make the host document the active one again (opening and
        /// discarding sheet documents during measurement can leave the active
        /// document pointing elsewhere, which breaks LayoutManager operations).
        /// Document.Activate is not in every API surface, hence reflection.
        /// </summary>
        private void ActivateHostDocument()
        {
            try
            {
                if (_doc == null) return;
                try
                {
                    DocumentCollection docs = Application.DocumentManager;
                    if (docs != null && docs.MdiActiveDocument == _doc) return;
                }
                catch { }
                MethodInfo activate = _doc.GetType().GetMethod("Activate", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (activate != null) { activate.Invoke(_doc, null); return; }
                try
                {
                    DocumentCollection docs2 = Application.DocumentManager;
                    MethodInfo activateDoc = docs2.GetType().GetMethod("ActivateDocument", BindingFlags.Public | BindingFlags.Instance);
                    if (activateDoc != null)
                    {
                        ParameterInfo[] ps = activateDoc.GetParameters();
                        if (ps.Length == 1 && ps[0].ParameterType == _doc.GetType()) activateDoc.Invoke(docs2, new object[] { _doc });
                    }
                }
                catch { }
            }
            catch { }
        }

        private ObjectId CreateLayout(string name)
        {
            try
            {
                ActivateHostDocument();
                object manager = LayoutManager.Current;
                string[] candidateMethods = new string[] { "CreateLayout", "AddLayout" };
                for (int i = 0; i < candidateMethods.Length; i++)
                {
                    MethodInfo method = FindStringMethod(manager.GetType(), candidateMethods[i]);
                    if (method != null)
                    {
                        method.Invoke(manager, new object[] { name });
                        return LayoutManager.Current.GetLayoutId(name);
                    }
                }
                Log.Warn("DwgMerger: no layout creation method (CreateLayout/AddLayout) was found on LayoutManager; layout '" + name + "' was not created.");
                return ObjectId.Null;
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: creating layout '" + name + "' failed: " + ex.Message);
                return ObjectId.Null;
            }
        }

        private static MethodInfo FindStringMethod(Type type, string name)
        {
            MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                if (!string.Equals(methods[i].Name, name, StringComparison.Ordinal)) continue;
                ParameterInfo[] parameters = methods[i].GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(string)) return methods[i];
            }
            return null;
        }

        private static void CopyPageSetup(Layout srcLayout, Layout dstLayout)
        {
            // Page-setup members differ between AutoCAD versions (some are read-only
            // properties, others methods), so copy by reflection: every item is
            // attempted independently and failures are ignored.
            string[] propertyNames = new string[]
            {
                "TabOrder", "PlotArea", "PlotCentered", "PlotRotation", "PlotStyleTable",
                "PlotType", "ScaleToFit", "PlotOrigin", "PlotWindowArea"
            };
            for (int i = 0; i < propertyNames.Length; i++)
            {
                CopyProperty(srcLayout, dstLayout, propertyNames[i]);
            }

            object paperSize = GetPropertyValue(srcLayout, "PaperSize");
            if (paperSize != null)
            {
                if (!SetPropertyValue(dstLayout, "PaperSize", paperSize))
                {
                    CallMethod(dstLayout, "SetPaperSize", new object[] { paperSize });
                }
            }

            object mediaName = GetPropertyValue(srcLayout, "CanonicalMediaName");
            if (mediaName != null)
            {
                object paperUnits = GetPropertyValue(srcLayout, "PaperUnits");
                if (paperUnits == null)
                {
                    MethodInfo unitsMethod = FindParameterlessMethod(srcLayout.GetType(), "PaperUnits");
                    if (unitsMethod != null)
                    {
                        try { paperUnits = unitsMethod.Invoke(srcLayout, null); }
                        catch { paperUnits = null; }
                    }
                }
                bool called = false;
                if (paperUnits != null)
                {
                    called = CallMethod(dstLayout, "SetCanonicalMediaName", new object[] { mediaName, paperUnits });
                }
                if (!called)
                {
                    CallMethod(dstLayout, "SetCanonicalMediaName", new object[] { mediaName });
                }
            }
        }

        private static MethodInfo FindParameterlessMethod(Type type, string name)
        {
            MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                if (string.Equals(methods[i].Name, name, StringComparison.Ordinal) && methods[i].GetParameters().Length == 0 && methods[i].ReturnType != typeof(void))
                {
                    return methods[i];
                }
            }
            return null;
        }

        private static object GetPropertyValue(object target, string propertyName)
        {
            try
            {
                PropertyInfo property = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null || !property.CanRead) return null;
                return property.GetValue(target, null);
            }
            catch { return null; }
        }

        private static bool SetPropertyValue(object target, string propertyName, object value)
        {
            try
            {
                PropertyInfo property = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null || !property.CanWrite) return false;
                if (value != null && !property.PropertyType.IsInstanceOfType(value)) return false;
                property.SetValue(target, value, null);
                return true;
            }
            catch { return false; }
        }

        private static void CopyProperty(object src, object dst, string propertyName)
        {
            object value = GetPropertyValue(src, propertyName);
            if (value != null) SetPropertyValue(dst, propertyName, value);
        }

        private static bool CallMethod(object target, string methodName, object[] args)
        {
            try
            {
                MethodInfo[] methods = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance);
                for (int i = 0; i < methods.Length; i++)
                {
                    if (!string.Equals(methods[i].Name, methodName, StringComparison.Ordinal)) continue;
                    ParameterInfo[] parameters = methods[i].GetParameters();
                    if (parameters.Length != args.Length) continue;
                    bool compatible = true;
                    for (int a = 0; a < args.Length; a++)
                    {
                        if (args[a] != null && !parameters[a].ParameterType.IsInstanceOfType(args[a])) { compatible = false; break; }
                    }
                    if (!compatible) continue;
                    methods[i].Invoke(target, args);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void TrySet(Action action)
        {
            try { action(); } catch { }
        }

        private void AdjustLayoutViewports(Transaction tr, SheetManifestEntry entry, double factor, Vector3d delta)
        {
            try
            {
                SheetInventory inventory;
                if (!_inventories.TryGetValue(entry.Index, out inventory) || inventory == null || inventory.LayoutNames.Count == 0) return;
                ObjectId layoutId = LayoutManager.Current.GetLayoutId(inventory.LayoutNames[0]);
                if (layoutId.IsNull) return;
                Layout layout = tr.GetObject(layoutId, OpenMode.ForRead) as Layout;
                if (layout == null) return;
                AdjustViewportsInBlock(tr, layout.BlockTableRecordId, factor, delta, entry.IncludeModelSpace);
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: host layout viewport adjustment skipped: " + ex.Message);
            }
        }

        private void AdjustClonedViewports(Transaction tr, IdMapping mapping, double factor, Vector3d delta, bool includeModel)
        {
            try
            {
                foreach (DictionaryEntry entry in mapping)
                {
                    IdPair pair = (IdPair)entry.Value;
                    ObjectId newId = PairTargetId(pair);
                    if (newId.IsNull) continue;
                    try
                    {
                        Viewport viewport = tr.GetObject(newId, OpenMode.ForWrite) as Viewport;
                        if (viewport == null) continue;
                        AdjustViewport(viewport, factor, delta, includeModel);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private void AdjustViewportsInBlock(Transaction tr, ObjectId btrId, double factor, Vector3d delta, bool includeModel)
        {
            if (btrId.IsNull) return;
            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null) return;
            List<ObjectId> ids = new List<ObjectId>();
            foreach (ObjectId id in btr) ids.Add(id);
            for (int i = 0; i < ids.Count; i++)
            {
                try
                {
                    Viewport viewport = tr.GetObject(ids[i], OpenMode.ForWrite) as Viewport;
                    if (viewport == null) continue;
                    AdjustViewport(viewport, factor, delta, includeModel);
                }
                catch { }
            }
        }

        private static PropertyInfo _pairValueProperty;
        private static bool _pairValueLookupDone;

        private static ObjectId PairTargetId(IdPair pair)
        {
            try
            {
                if (!_pairValueLookupDone)
                {
                    _pairValueLookupDone = true;
                    string[] candidates = new string[] { "Value", "ValueId", "TargetId", "NewId" };
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        PropertyInfo prop = typeof(IdPair).GetProperty(candidates[i], BindingFlags.Public | BindingFlags.Instance);
                        if (prop != null && prop.PropertyType == typeof(ObjectId))
                        {
                            _pairValueProperty = prop;
                            break;
                        }
                    }
                }
                if (_pairValueProperty == null) return ObjectId.Null;
                object value = _pairValueProperty.GetValue(pair, null);
                return value is ObjectId ? (ObjectId)value : ObjectId.Null;
            }
            catch { return ObjectId.Null; }
        }

        private static void AdjustViewport(Viewport viewport, double factor, Vector3d delta, bool includeModel)
        {
            // A layout viewport shows model space; when its sheet tile moved (and possibly
            // scaled), the view must follow so the layout still shows its own drawing.
            // ViewCenter/ViewWidth differ between AutoCAD versions, hence reflection.
            if (!includeModel) return;

            object center = GetPropertyValue(viewport, "ViewCenter");
            if (center is Point2d)
            {
                Point2d c = (Point2d)center;
                SetPropertyValue(viewport, "ViewCenter", new Point2d(c.X + delta.X, c.Y + delta.Y));
            }
            else if (center is Point3d)
            {
                Point3d c = (Point3d)center;
                SetPropertyValue(viewport, "ViewCenter", new Point3d(c.X + delta.X, c.Y + delta.Y, c.Z + delta.Z));
            }

            if (factor != 1.0 && factor > 0)
            {
                ScaleDoubleProperty(viewport, "ViewHeight", factor);
                ScaleDoubleProperty(viewport, "ViewWidth", factor);
            }
        }

        private static void ScaleDoubleProperty(object target, string propertyName, double factor)
        {
            object value = GetPropertyValue(target, propertyName);
            if (value is double)
            {
                SetPropertyValue(target, propertyName, (double)value * factor);
            }
        }

        private void CleanupTargetLayouts()
        {
            try
            {
                List<LayoutInfo> layouts;
                using (Transaction tr = StartTx(_target))
                {
                    layouts = GetLayouts(_target, tr);
                    tr.Commit();
                }
                for (int i = 0; i < layouts.Count; i++)
                {
                    string name = layouts[i].Name;
                    if (!NameRules.ContainsIgnoreCase(_assignedLayoutNames, name))
                    {
                        DeleteLayout(name);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: layout cleanup had trouble (non-fatal): " + ex.Message);
            }
        }

        private void DeleteAllNonModelLayouts()
        {
            List<string> names = SafeLayoutNames();
            for (int i = 0; i < names.Count; i++)
            {
                if (!string.Equals(names[i], "Model", StringComparison.OrdinalIgnoreCase))
                {
                    DeleteLayout(names[i]);
                }
            }
        }

        private void DeleteLayout(string name)
        {
            try
            {
                try
                {
                    if (string.Equals(LayoutManager.Current.CurrentLayout, name, StringComparison.OrdinalIgnoreCase))
                    {
                        LayoutManager.Current.CurrentLayout = "Model";
                    }
                }
                catch { }
                LayoutManager.Current.DeleteLayout(name);
                _assignedLayoutNames.Remove(name);
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: could not delete layout '" + name + "' (non-fatal): " + ex.Message);
            }
        }

        private List<string> SafeLayoutNames()
        {
            List<string> names = new List<string>();
            names.Add("Model");
            try
            {
                using (Transaction tr = StartTx(_target))
                {
                    List<LayoutInfo> layouts = GetLayouts(_target, tr);
                    for (int i = 0; i < layouts.Count; i++) names.Add(layouts[i].Name);
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: layout enumeration failed (non-fatal): " + ex.Message);
            }
            return names;
        }

        private void DeleteAllModelSpaceEntities()
        {
            try
            {
                using (Transaction tr = StartTx(_target))
                {
                    ObjectId modelId = ModelSpaceId(tr);
                    if (modelId.IsNull) { tr.Commit(); return; }
                    BlockTableRecord btr = tr.GetObject(modelId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null) { tr.Commit(); return; }
                    List<ObjectId> ids = new List<ObjectId>();
                    foreach (ObjectId id in btr) ids.Add(id);
                    for (int i = 0; i < ids.Count; i++)
                    {
                        try
                        {
                            Entity entity = tr.GetObject(ids[i], OpenMode.ForWrite) as Entity;
                            if (entity != null) entity.Erase();
                        }
                        catch { }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: clearing model space failed (non-fatal): " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- verify + save

        private void CopyImagesAndCheckFonts()
        {
            string outputFolder = string.IsNullOrEmpty(_manifest.OutputPath) ? string.Empty : (Path.GetDirectoryName(_manifest.OutputPath) ?? string.Empty);
            string fontsDir = FindFontsDirectory();

            for (int i = 0; i < _manifest.Sheets.Count; i++)
            {
                SheetManifestEntry entry = _manifest.Sheets[i];
                if (entry == null) continue;
                SheetMergeOutcome outcome = OutcomeFor(entry);
                SheetInventory inventory;
                if (!_inventories.TryGetValue(entry.Index, out inventory) || inventory == null) continue;

                for (int f = 0; f < inventory.Fonts.Count; f++)
                {
                    string font = inventory.Fonts[f];
                    if (!FontExists(font, fontsDir)) outcome.MissingFonts.Add(font);
                }

                for (int im = 0; im < inventory.ImagePaths.Count; im++)
                {
                    string imagePath = inventory.ImagePaths[im];
                    if (string.IsNullOrEmpty(imagePath)) continue;
                    string fileName = Path.GetFileName(imagePath);
                    string beside = string.IsNullOrEmpty(outputFolder) ? null : Path.Combine(outputFolder, fileName);
                    try
                    {
                        if (!File.Exists(imagePath))
                        {
                            if (!outcome.MissingImages.Contains(imagePath)) outcome.MissingImages.Add(imagePath);
                        }
                        else if (!string.IsNullOrEmpty(beside) && !string.Equals(Path.GetDirectoryName(Path.GetFullPath(imagePath)), Path.GetFullPath(outputFolder), StringComparison.OrdinalIgnoreCase))
                        {
                            string dest = beside;
                            int suffix = 2;
                            while (File.Exists(dest))
                            {
                                dest = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(fileName) + " (" + suffix + ")" + Path.GetExtension(fileName));
                                suffix++;
                            }
                            File.Copy(imagePath, dest, false);
                            outcome.CopiedImages.Add(Path.GetFileName(dest));
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("DwgMerger: image copy failed for '" + imagePath + "': " + ex.Message);
                        if (!outcome.MissingImages.Contains(imagePath)) outcome.MissingImages.Add(imagePath);
                    }
                }
            }
        }

        private string FindFontsDirectory()
        {
            try
            {
                object prefix = Application.GetSystemVariable("ACADPREFIX");
                if (prefix != null)
                {
                    string dir = Path.Combine(prefix.ToString(), "Fonts");
                    if (Directory.Exists(dir)) return dir;
                }
            }
            catch { }
            return null;
        }

        private bool FontExists(string font, string fontsDir)
        {
            if (string.IsNullOrEmpty(font)) return true;
            try
            {
                string candidate = Path.GetFileName(font);
                if (!string.IsNullOrEmpty(fontsDir) && File.Exists(Path.Combine(fontsDir, candidate))) return true;
                string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (!string.IsNullOrEmpty(windowsFonts) && File.Exists(Path.Combine(windowsFonts, candidate))) return true;
                // SHX fonts without an extension may still resolve through AutoCAD's search path.
                if (candidate.IndexOf('.') < 0) return true;
            }
            catch { }
            return false;
        }

        private void VerifyLayersAndAudit()
        {
            // Layer check: final layer list must equal the union of the exported sheets'
            // layers — nothing added by the merger, nothing lost.
            HashSet<string> expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, SheetInventory> pair in _inventories)
            {
                for (int i = 0; i < pair.Value.Layers.Count; i++) expected.Add(pair.Value.Layers[i]);
            }

            List<string> finalLayers = new List<string>();
            try
            {
                using (Transaction tr = StartTx(_target))
                {
                    LayerTable table = tr.GetObject(_target.LayerTableId, OpenMode.ForRead) as LayerTable;
                    if (table != null)
                    {
                        foreach (ObjectId id in table)
                        {
                            LayerTableRecord record = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                            if (record != null && !string.IsNullOrEmpty(record.Name)) finalLayers.Add(record.Name);
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: layer inventory failed: " + ex.Message);
            }
            _result.FinalLayers = finalLayers;

            List<string> missing = new List<string>();
            foreach (string layer in expected)
            {
                if (!NameRules.ContainsIgnoreCase(new HashSet<string>(finalLayers, StringComparer.OrdinalIgnoreCase), layer)) missing.Add(layer);
            }
            List<string> extra = new List<string>();
            HashSet<string> finalSet = new HashSet<string>(finalLayers, StringComparer.OrdinalIgnoreCase);
            foreach (string layer in finalLayers)
            {
                if (!expected.Contains(layer)) extra.Add(layer);
            }

            _result.LayerCheckPassed = missing.Count == 0 && extra.Count == 0;
            if (!_result.LayerCheckPassed)
            {
                if (missing.Count > 0) _result.Warnings.Add("Layer check: expected layer(s) missing from the merged file: " + string.Join(", ", missing.ToArray()));
                if (extra.Count > 0) _result.Warnings.Add("Layer check: unexpected layer(s) in the merged file (these came from the host sheet): " + string.Join(", ", extra.ToArray()));
            }

            // Bind any external references that slipped through, so none remain.
            // Unconditional: Revit sheet exports reference view geometry via
            // X1-style external blocks; unbound, the merged plans would be
            // empty once the temporary workspace is cleaned up.
            {
                try
                {
                    BindExternalReferences();
                    if (_sawXref) _result.Warnings.Add("External references found in exported sheets were bound into the merged file.");
                }
                catch (Exception ex)
                {
                    Log.Warn("DwgMerger: BindXrefs failed (non-fatal): " + ex.Message);
                    _result.Warnings.Add("External references could not be bound automatically (" + ex.Message + "); check the merged DWG for unresolved references.");
                }
            }

            try
            {
                AuditDatabase();
                _result.AuditPassed = true;
                _result.AuditErrorCount = 0;
            }
            catch (Exception ex)
            {
                _result.AuditPassed = false;
                _result.AuditErrorCount = 1;
                _result.Warnings.Add("AutoCAD audit reported a problem: " + ex.Message);
                Log.Warn("DwgMerger: audit reported an issue: " + ex.Message);
            }
        }

        private void BindExternalReferences()
        {
            // BindXrefs signatures differ between AutoCAD versions:
            //   older: BindXrefs(bool bindExternalRefs, string prefix)
            //   newer: BindXrefs(ObjectIdCollection externalRefs, bool bindImages)
            // Invoke whichever exists on the host AutoCAD version.
            MethodInfo[] methods = _target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                if (!string.Equals(methods[i].Name, "BindXrefs", StringComparison.Ordinal)) continue;
                ParameterInfo[] parameters = methods[i].GetParameters();
                if (parameters.Length == 2 && parameters[0].ParameterType == typeof(ObjectIdCollection))
                {
                    ObjectIdCollection xrefIds = new ObjectIdCollection();
                    using (Transaction tr = StartTx(_target))
                    {
                        BlockTable blocks = tr.GetObject(_target.BlockTableId, OpenMode.ForRead) as BlockTable;
                        if (blocks != null)
                        {
                            foreach (ObjectId id in blocks)
                            {
                                try
                                {
                                    BlockTableRecord btr = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
                                    if (btr != null && IsXrefBlock(btr)) xrefIds.Add(id);
                                }
                                catch { }
                            }
                        }
                        tr.Commit();
                    }
                    methods[i].Invoke(_target, new object[] { xrefIds, true });
                    return;
                }
                if (parameters.Length == 2 && parameters[0].ParameterType == typeof(bool))
                {
                    methods[i].Invoke(_target, new object[] { true, string.Empty });
                    return;
                }
            }
            throw new InvalidOperationException("No BindXrefs method was found on this AutoCAD version.");
        }

        private void AuditDatabase()
        {
            // Audit is an extension method whose signature changed across versions
            // (DatabaseExtension.Audit(db, bool, bool) in 2025). Invoke reflectively:
            // throwOnError behaviour is requested with the first bool = true where the
            // overload has two bools; older parameterless Audit() is used if present.
            Assembly acadAssembly = typeof(Database).Assembly;
            Type extensionType = acadAssembly.GetType("Autodesk.AutoCAD.DatabaseServices.DatabaseExtension");
            if (extensionType != null)
            {
                MethodInfo[] methods = extensionType.GetMethods(BindingFlags.Public | BindingFlags.Static);
                for (int i = 0; i < methods.Length; i++)
                {
                    if (!string.Equals(methods[i].Name, "Audit", StringComparison.Ordinal)) continue;
                    ParameterInfo[] parameters = methods[i].GetParameters();
                    if (parameters.Length == 0 || parameters[0].ParameterType != typeof(Database)) continue;
                    object[] args = new object[parameters.Length];
                    args[0] = _target;
                    for (int a = 1; a < parameters.Length; a++)
                    {
                        args[a] = parameters[a].ParameterType == typeof(bool) ? (object)true : null;
                    }
                    try
                    {
                        methods[i].Invoke(null, args);
                        return;
                    }
                    catch (TargetInvocationException tie)
                    {
                        if (tie.InnerException != null) throw tie.InnerException;
                        throw;
                    }
                }
            }
            throw new InvalidOperationException("No Audit method was found on this AutoCAD version.");
        }

        private static DwgVersion ParseDwgVersion(string requested)
        {
            string[] candidates = new string[]
            {
                requested, "Ac2018", "Ac2021", "Ac2013", "Ac2010", "Ac2007", "Current", "Unknown"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (string.IsNullOrEmpty(candidates[i])) continue;
                try
                {
                    return (DwgVersion)Enum.Parse(typeof(DwgVersion), candidates[i], true);
                }
                catch { }
            }
            Array values = Enum.GetValues(typeof(DwgVersion));
            return values.Length > 0 ? (DwgVersion)values.GetValue(values.Length - 1) : default(DwgVersion);
        }

        private void SaveOutput()
        {
            CleanupMeasureBlocks();
            DwgVersion version = ParseDwgVersion(_manifest.OutputDwgVersion);

            string outputFolder = Path.GetDirectoryName(_manifest.OutputPath);
            if (!string.IsNullOrEmpty(outputFolder)) Directory.CreateDirectory(outputFolder);
            try
            {
                ExtentInfo finalExtents = new ExtentInfo();
                if (TryHeaderExtents(_target, finalExtents))
                {
                    Log.Info("DwgMerger: final header extents size=" + finalExtents.Width + "x" + finalExtents.Height);
                }
            }
            catch (Exception ex) { Log.Warn("DwgMerger: final extents check had trouble (non-fatal): " + ex.Message); }
            _target.SaveAs(_manifest.OutputPath, version);

            try
            {
                FileInfo info = new FileInfo(_manifest.OutputPath);
                _result.OutputFileSizeBytes = info.Length;
            }
            catch { }

            try
            {
                List<string> names = SafeLayoutNames();
                int count = 0;
                for (int i = 0; i < names.Count; i++)
                {
                    if (!string.Equals(names[i], "Model", StringComparison.OrdinalIgnoreCase)) count++;
                }
                _result.LayoutCount = count;
            }
            catch { }
        }

        private void FinishResult()
        {
            _result.Sheets = new List<SheetMergeOutcome>();
            int merged = 0;
            for (int i = 0; i < _manifest.Sheets.Count; i++)
            {
                SheetManifestEntry entry = _manifest.Sheets[i];
                SheetMergeOutcome outcome = OutcomeFor(entry);
                _result.Sheets.Add(outcome);
                if (outcome.Merged) merged++;
                if (!string.IsNullOrEmpty(outcome.Error))
                {
                    _result.Warnings.Add(entry.SheetNumber + ": " + outcome.Error);
                }
            }
            if (merged == 0)
            {
                _result.Success = false;
                if (string.IsNullOrEmpty(_result.Message)) _result.Message = "No sheets were merged.";
            }
            else
            {
                _result.Success = true;
                _result.Message = merged + " sheet(s) merged into '" + _manifest.OutputPath + "'.";
            }
            if (_result.Warnings.Count > 0 && string.IsNullOrEmpty(_result.Message)) _result.Message = "Merged with warnings.";
        }

        // ---------------------------------------------------------------- inventory

        private SheetInventory CollectInventory(Database db)
        {
            SheetInventory inventory = new SheetInventory();
            Database previousWorkingDatabase = null;
            bool switchedWorkingDatabase = false;
            try
            {
                try { previousWorkingDatabase = HostApplicationServices.WorkingDatabase; HostApplicationServices.WorkingDatabase = db; switchedWorkingDatabase = true; }
                catch (Exception ex) { switchedWorkingDatabase = false; Log.Warn("DwgMerger: could not set working database for measurement (extents may be limited): " + ex.Message); }
            using (Transaction tr = StartTx(db))
            {
                try
                {
                    LayerTable layers = tr.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                    if (layers != null)
                    {
                        foreach (ObjectId id in layers)
                        {
                            LayerTableRecord record = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                            if (record != null && !string.IsNullOrEmpty(record.Name)) inventory.Layers.Add(record.Name);
                        }
                    }
                }
                catch { }

                try
                {
                    TextStyleTable styles = tr.GetObject(db.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                    if (styles != null)
                    {
                        foreach (ObjectId id in styles)
                        {
                            TextStyleTableRecord record = tr.GetObject(id, OpenMode.ForRead) as TextStyleTableRecord;
                            if (record == null) continue;
                            AddDistinct(inventory.Fonts, record.FileName);
                            AddDistinct(inventory.Fonts, record.BigFontFileName);
                        }
                    }
                }
                catch { }

                try
                {
                    BlockTable blocks = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blocks != null)
                    {
                        foreach (ObjectId id in blocks)
                        {
                            BlockTableRecord btr = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
                            if (btr != null && IsXrefBlock(btr) && !string.IsNullOrEmpty(btr.Name)) inventory.XrefBlocks.Add(btr.Name);
                        }
                    }
                }
                catch { }

                try { inventory.XrefFilePaths = ResolveXrefPaths(db, tr); } catch { }

                List<LayoutInfo> layouts = GetLayouts(db, tr);
                for (int i = 0; i < layouts.Count; i++) inventory.LayoutNames.Add(layouts[i].Name);

                // Model extents + raster image inventory.
                Database innerPreviousWorkingDatabase = null;
                try
                {
                    // Entities in a side database often refuse GeometricExtents
                    // unless their database is the working database. Revit sheet
                    // exports are mostly block references, so without this switch
                    // every tile measures as empty.
                    try
                    {
                        innerPreviousWorkingDatabase = HostApplicationServices.WorkingDatabase;
                        HostApplicationServices.WorkingDatabase = db;
                    }
                    catch { innerPreviousWorkingDatabase = null; }

                    ObjectId modelId = ModelSpaceId(tr, db);
                    BlockTableRecord model = tr.GetObject(modelId, OpenMode.ForRead) as BlockTableRecord;
                    if (model != null)
                    {
                        foreach (ObjectId id in model)
                        {
                            Entity entity = null;
                            try { entity = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { }
                            if (entity == null) continue;
                            inventory.ModelExtents.EntityCount++;
                            string entityTypeName = entity.GetType().Name;
                            if (!inventory.ModelEntityTypeNames.Contains(entityTypeName) && inventory.ModelEntityTypeNames.Count < 8)
                            {
                                inventory.ModelEntityTypeNames.Add(entityTypeName);
                            }
                            BlockReference brDiag = entity as BlockReference;
                            if (brDiag != null)
                            {
                                try
                                {
                                    BlockTableRecord defDiag = tr.GetObject(brDiag.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                                    int defCount = 0;
                                    string defName = "?";
                                    if (defDiag != null)
                                    {
                                        defName = defDiag.Name;
                                        foreach (ObjectId did in defDiag) defCount++;
                                    }
                                    Log.Info("DwgMerger: model block reference -> block '" + defName + "' with " + defCount + " definition entities, position=(" + brDiag.Position.X + "," + brDiag.Position.Y + ")");
                                }
                                catch (Exception ex) { Log.Warn("DwgMerger: block reference diagnosis failed: " + ex.Message); }
                            }
                            ExtentInfo measured = MeasureEntity(tr, entity, 0, inventory);
                            if (measured.Has)
                            {
                                inventory.ModelExtents.Add(measured.MinX, measured.MinY, measured.MinZ);
                                inventory.ModelExtents.Add(measured.MaxX, measured.MaxY, measured.MaxZ);
                            }
                            RasterImage raster = entity as RasterImage;
                            if (raster != null)
                            {
                                try
                                {
                                    ObjectId defId = RasterImageDefIdOf(raster);
                                    if (!defId.IsNull)
                                    {
                                        RasterImageDef def = tr.GetObject(defId, OpenMode.ForRead) as RasterImageDef;
                                        if (def != null) AddDistinct(inventory.ImagePaths, def.SourceFileName);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("DwgMerger: model inventory failed (non-fatal): " + ex.Message);
                }
                finally
                {
                    try { if (innerPreviousWorkingDatabase != null) HostApplicationServices.WorkingDatabase = innerPreviousWorkingDatabase; } catch { }
                }

                // Fallbacks when model-space entities could not be measured:
                // (1) the sheet layout's paper-space block (some exports keep the
                //     sheet geometry there), (2) the DWG header extents.
                if (!inventory.ModelExtents.Has && layouts.Count > 0)
                {
                    try
                    {
                        BlockTableRecord paperBlock = tr.GetObject(layouts[0].BlockTableRecordId, OpenMode.ForRead) as BlockTableRecord;
                        if (paperBlock != null)
                        {
                            ExtentInfo paperExtents = new ExtentInfo();
                            foreach (ObjectId pid in paperBlock)
                            {
                                Entity pe = null;
                                try { pe = tr.GetObject(pid, OpenMode.ForRead) as Entity; } catch { }
                                if (pe == null || pe is Viewport) continue;
                                inventory.PaperEntityCount++;
                                ExtentInfo m = MeasureEntity(tr, pe, 0, inventory);
                                if (m.Has)
                                {
                                    paperExtents.Add(m.MinX, m.MinY, m.MinZ);
                                    paperExtents.Add(m.MaxX, m.MaxY, m.MaxZ);
                                }
                            }
                            if (paperExtents.Has)
                            {
                                inventory.ModelExtents = paperExtents;
                                inventory.ContentBlockName = paperBlock.Name;
                                inventory.ContentSource = "paper";
                            }
                        }
                    }
                    catch (Exception ex) { Log.Warn("DwgMerger: paper-space measurement failed (non-fatal): " + ex.Message); }
                }
                if (!inventory.ModelExtents.Has && TryHeaderExtents(db, inventory.ModelExtents))
                {
                    inventory.ContentSource = "header";
                }
                tr.Commit();
            }
            }
            finally
            {
                try { if (switchedWorkingDatabase) HostApplicationServices.WorkingDatabase = previousWorkingDatabase; } catch { }
            }
            return inventory;
        }

        private static ObjectId RasterImageDefIdOf(RasterImage raster)
        {
            try
            {
                PropertyInfo prop = raster.GetType().GetProperty("RasterImageDefId", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null)
                {
                    object value = prop.GetValue(raster, null);
                    if (value is ObjectId && !((ObjectId)value).IsNull) return (ObjectId)value;
                }
                // Newer API: the image definition may be reachable via ImageDef.
                prop = raster.GetType().GetProperty("ImageDef", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null)
                {
                    object value = prop.GetValue(raster, null);
                    if (value is ObjectId && !((ObjectId)value).IsNull) return (ObjectId)value;
                }
            }
            catch { }
            return ObjectId.Null;
        }

        private static void RecordExtentsError(SheetInventory inventory, Exception ex)
        {
            if (string.IsNullOrEmpty(inventory.ExtentsError)) inventory.ExtentsError = ex.Message;
        }

        private static void AddTo(ExtentInfo target, Extents3d ext)
        {
            target.Add(ext.MinPoint.X, ext.MinPoint.Y, ext.MinPoint.Z);
            target.Add(ext.MaxPoint.X, ext.MaxPoint.Y, ext.MaxPoint.Z);
        }

        /// <summary>
        /// Measures an entity's extents. Block references in a side database commonly
        /// throw eNullExtents (Revit sheet exports put each view/titleblock in model
        /// space as a block reference), so fall back to measuring the block definition's
        /// entities and transforming them by the block reference's matrix.
        /// </summary>
        private static ExtentInfo MeasureEntity(Transaction tr, Entity entity, int depth, SheetInventory inventory)
        {
            ExtentInfo result = new ExtentInfo();
            if (inventory != null && entity != null)
            {
                string tn = entity.GetType().Name;
                if (!inventory.MeasuredTypeNames.Contains(tn) && inventory.MeasuredTypeNames.Count < 16) inventory.MeasuredTypeNames.Add(tn);
            }
            if (!(entity is BlockReference))
            {
                try
                {
                    AddTo(result, entity.GeometricExtents);
                    return result;
                }
                catch (Exception ex) { RecordExtentsError(inventory, ex); }

                try
                {
                    // Bounds is Extents3d in older APIs and Extents3d? in 2025+;
                    // assigning to a nullable compiles against both.
                    Extents3d? bounds = entity.Bounds;
                    if (bounds.HasValue)
                    {
                        AddTo(result, bounds.Value);
                        return result;
                    }
                }
                catch (Exception ex) { RecordExtentsError(inventory, ex); }
            }

            if (TryManualExtents(entity, result)) return result;

            if (depth >= 6 || tr == null) return result;
            BlockReference blockRef = entity as BlockReference;
            if (blockRef == null) return result;
            try
            {
                BlockTableRecord blockDef = tr.GetObject(blockRef.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (blockDef == null) return result;
                Matrix3d matrix = blockRef.BlockTransform;
                foreach (ObjectId subId in blockDef)
                {
                    Entity sub = null;
                    try { sub = tr.GetObject(subId, OpenMode.ForRead) as Entity; } catch { }
                    if (sub == null) continue;
                    ExtentInfo subInfo = MeasureEntity(tr, sub, depth + 1, inventory);
                    if (!subInfo.Has) continue;
                    AddTransformed(result, subInfo, matrix);
                }
            }
            catch (Exception ex) { RecordExtentsError(inventory, ex); if (depth == 0) Log.Warn("DwgMerger: block content measurement had trouble (non-fatal): " + ex.Message); }
            if (!result.Has) TryExplodeMeasure(entity, tr, depth, inventory, result);
            return result;
        }

        /// <summary>
        /// Explode-based measurement: flatten a block reference into its leaf
        /// entities and measure those. Works even when block-definition traversal
        /// or GeometricExtents refuse (AutoCAD 2024 does both for some
        /// Revit-exported blocks).
        /// </summary>
        private static void TryExplodeMeasure(Entity entity, Transaction tr, int depth, SheetInventory inventory, ExtentInfo result)
        {
            BlockReference br = entity as BlockReference;
            if (br == null || depth >= 6) return;
            DBObjectCollection parts = new DBObjectCollection();
            try { br.Explode(parts); }
            catch (Exception ex)
            {
                if (depth == 0) Log.Warn("DwgMerger: explode of block reference failed (non-fatal): " + ex.Message);
                return;
            }
            foreach (DBObject part in parts)
            {
                Entity pe = part as Entity;
                if (pe == null) continue;
                try
                {
                    ExtentInfo subInfo = MeasureEntity(tr, pe, depth + 1, inventory);
                    if (subInfo.Has)
                    {
                        result.Add(subInfo.MinX, subInfo.MinY, subInfo.MinZ);
                        result.Add(subInfo.MaxX, subInfo.MaxY, subInfo.MaxZ);
                    }
                }
                catch { }
                finally { try { pe.Dispose(); } catch { } }
            }
            if (depth == 0)
            {
                string bname = "?";
                try { bname = br.Name; } catch { }
                Log.Info("DwgMerger: explode measure of block '" + bname + "': parts=" + parts.Count + " has=" + result.Has);
            }
        }

        private static void AddTransformed(ExtentInfo target, ExtentInfo source, Matrix3d matrix)
        {
            double[] xs = new double[] { source.MinX, source.MaxX };
            double[] ys = new double[] { source.MinY, source.MaxY };
            double[] zs = new double[] { source.MinZ, source.MaxZ };
            for (int i = 0; i < 2; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    for (int k = 0; k < 2; k++)
                    {
                        Point3d corner = new Point3d(xs[i], ys[j], zs[k]).TransformBy(matrix);
                        target.Add(corner.X, corner.Y, corner.Z);
                    }
                }
            }
        }

        /// <summary>
        /// Last-resort content discovery: if the model-space block references yield
        /// no measurable geometry at all, scan the block table for any block that
        /// does contain measurable entities and use it as the sheet content
        /// (Pass 2 clones from ContentBlockName, so measurement and cloning stay
        /// consistent). Named blocks are tried first, then anonymous ones.
        /// </summary>
        private static void DiscoverBlockContent(Database db, Transaction tr, SheetInventory inventory)
        {
            try
            {
                BlockTable blocks = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (blocks == null) return;
                int examined = 0;
                ExtentInfo best = null;
                string bestName = null;
                string bestSource = null;
                double bestArea = -1.0;
                for (int pass = 0; pass < 2 && !inventory.ModelExtents.Has; pass++)
                {
                    foreach (ObjectId id in blocks)
                    {
                        if (inventory.ModelExtents.Has || examined > 50000) break;
                        BlockTableRecord btr = null;
                        try { btr = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord; } catch { }
                        if (btr == null) continue;
                        bool isLayout = false;
                        try { isLayout = btr.IsLayout; } catch { }
                        if (isLayout) continue;
                        string bname = null;
                        try { bname = btr.Name; } catch { }
                        if (string.IsNullOrEmpty(bname)) continue;
                        if (string.Equals(bname, "*Model_Space", StringComparison.OrdinalIgnoreCase)) continue;
                        if (bname.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase)) continue;
                        bool anonymous = false;
                        try { anonymous = btr.IsAnonymous; } catch { }
                        if (pass == 0 && anonymous) continue;
                        if (pass == 1 && !anonymous) continue;
                        try { if (IsXrefBlock(btr)) continue; } catch { }
                        ExtentInfo found = new ExtentInfo();
                        foreach (ObjectId eid in btr)
                        {
                            examined++;
                            if (examined > 50000) break;
                            Entity e = null;
                            try { e = tr.GetObject(eid, OpenMode.ForRead) as Entity; } catch { }
                            if (e == null || e is Viewport) continue;
                            ExtentInfo m = MeasureEntity(tr, e, 0, inventory);
                            if (m.Has)
                            {
                                found.Add(m.MinX, m.MinY, m.MinZ);
                                found.Add(m.MaxX, m.MaxY, m.MaxZ);
                            }
                        }
                        if (found.Has)
                        {
                            double foundArea = found.Width * found.Height;
                            if (best == null || foundArea > bestArea)
                            {
                                best = found;
                                bestArea = foundArea;
                                bestName = bname;
                                bestSource = pass == 0 ? "discovered" : "discovered-anonymous";
                            }
                        }
                    }
                }
                if (best != null && best.Has)
                {
                    inventory.ModelExtents = best;
                    inventory.ContentBlockName = bestName;
                    inventory.ContentSource = bestSource;
                    Log.Info("DwgMerger: content discovered in block '" + bestName + "' (source=" + bestSource + ", size=" + best.Width + "x" + best.Height + ")");
                }
            }
            catch (Exception ex) { Log.Warn("DwgMerger: block content discovery had trouble (non-fatal): " + ex.Message); }
        }

        /// <summary>
        /// Resolves external-reference block names (Revit sheet exports put each
        /// view in an X1-style xref block) to their DWG file paths via the
        /// database xref graph. The plan geometry can then be read directly
        /// from the sidecar DWG instead of opening the sheet as a document
        /// (which stack-overflows accoreconsole on these files).
        /// </summary>
        private static Dictionary<string, string> ResolveXrefPaths(Database db, Transaction tr)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                object graph = GetPropertyValue(db, "XrefGraph");
                if (graph == null)
                {
                    Log.Info("DwgMerger: xref graph unavailable on this database");
                    return result;
                }
                List<object> nodes = new List<object>();
                IEnumerable enumerable = graph as IEnumerable;
                if (enumerable != null)
                {
                    foreach (object node in enumerable) nodes.Add(node);
                }
                else
                {
                    try
                    {
                        object countObj = GetPropertyValue(graph, "Count");
                        PropertyInfo itemProp = graph.GetType().GetProperty("Item", BindingFlags.Public | BindingFlags.Instance);
                        if (itemProp != null && countObj is int)
                        {
                            int count = (int)countObj;
                            for (int i = 0; i < count; i++)
                            {
                                object node = itemProp.GetValue(graph, new object[] { i });
                                if (node != null) nodes.Add(node);
                            }
                        }
                    }
                    catch { }
                }
                if (nodes.Count == 0)
                {
                    try
                    {
                        List<string> propNames = new List<string>();
                        foreach (PropertyInfo pi in graph.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                        {
                            if (propNames.Count < 12) propNames.Add(pi.Name);
                        }
                        Log.Info("DwgMerger: xref graph probe type=" + graph.GetType().FullName + " props=[" + string.Join(",", propNames.ToArray()) + "]");
                    }
                    catch { }
                    return result;
                }
                string hostDir = null;
                try { hostDir = Path.GetDirectoryName(db.Filename); } catch { }
                foreach (object node in nodes)
                {
                    if (node == null) continue;
                    object idObj = GetPropertyValue(node, "BlockTableRecordId");
                    object fileObj = GetPropertyValue(node, "FileName");
                    string fileName = fileObj as string;
                    if (!(idObj is ObjectId) || string.IsNullOrEmpty(fileName)) continue;
                    ObjectId btrId = (ObjectId)idObj;
                    if (btrId.IsNull) continue;
                    string bname = null;
                    try
                    {
                        BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr != null) bname = btr.Name;
                    }
                    catch { }
                    string full = fileName;
                    try
                    {
                        if (!Path.IsPathRooted(full) && !string.IsNullOrEmpty(hostDir)) full = Path.GetFullPath(Path.Combine(hostDir, fileName));
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(bname) && !result.ContainsKey(bname))
                    {
                        result[bname] = full;
                        Log.Info("DwgMerger: xref block '" + bname + "' -> '" + full + "' exists=" + File.Exists(full));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: xref path resolution had trouble (non-fatal): " + ex.Message);
            }
            return result;
        }

        private static bool TryHeaderExtents(Database db, ExtentInfo target)
        {
            string[][] candidates = new string[][]
            {
                new string[] { "Extmin", "Extmax" },
                new string[] { "ExtMin", "ExtMax" }
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                object minObj = GetPropertyValue(db, candidates[i][0]);
                object maxObj = GetPropertyValue(db, candidates[i][1]);
                if (!(minObj is Point3d) || !(maxObj is Point3d)) continue;
                Point3d min = (Point3d)minObj;
                Point3d max = (Point3d)maxObj;
                Log.Info("DwgMerger: header extents via " + candidates[i][0] + ": (" + min.X + "," + min.Y + "," + min.Z + ") - (" + max.X + "," + max.Y + "," + max.Z + ")");
                if (Math.Abs(min.X) > 1e12 || Math.Abs(min.Y) > 1e12 || Math.Abs(max.X) > 1e12 || Math.Abs(max.Y) > 1e12) continue;
                if (!(min.X < max.X || min.Y < max.Y)) continue;
                target.Add(min.X, min.Y, min.Z);
                target.Add(max.X, max.Y, max.Z);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Last-resort measurement: clone the sheet's content block into a temporary
        /// block in the host (working) database and measure there, where AutoCAD
        /// computes extents reliably. The temporary block is erased immediately;
        /// <see cref="CleanupMeasureBlocks"/> sweeps any leftovers before saving.
        /// </summary>
        /// <summary>
        /// Measurement by opening the sheet DWG as a real (editor) document and
        /// measuring its model space there. Revit-exported block references
        /// refuse extents in secondary/side databases (eNullExtents everywhere:
        /// GeometricExtents, Bounds, definition traversal, explode, cloning),
        /// but a sheet opened as an actual drawing measures normally.
        /// The document is opened read-only and discarded afterwards.
        /// </summary>
        private ExtentInfo MeasureViaDocumentOpen(string path, SheetInventory inventory)
        {
            ExtentInfo result = new ExtentInfo();
            Document doc = null;
            try
            {
                try { doc = Application.DocumentManager.Open(path, true); }
                catch (Exception openEx) { Log.Warn("DwgMerger: could not open sheet as document '" + path + "': " + openEx.Message); return result; }
                if (doc == null) { Log.Warn("DwgMerger: opening sheet as document returned null for '" + path + "'"); return result; }
                DocumentLock docLock = null;
                try { docLock = doc.LockDocument(); } catch { }
                using (docLock)
                using (Transaction tr = StartTx(doc.Database))
                {
                    ObjectId modelId = ModelSpaceId(tr, doc.Database);
                    BlockTableRecord model = tr.GetObject(modelId, OpenMode.ForRead) as BlockTableRecord;
                    int seen = 0;
                    if (model != null)
                    {
                        foreach (ObjectId id in model)
                        {
                            Entity e = null;
                            try { e = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { }
                            if (e == null) continue;
                            seen++;
                            ExtentInfo m = MeasureEntity(tr, e, 0, inventory);
                            if (m.Has)
                            {
                                result.Add(m.MinX, m.MinY, m.MinZ);
                                result.Add(m.MaxX, m.MaxY, m.MaxZ);
                            }
                        }
                    }
                    Log.Info("DwgMerger: document-open measure result: has=" + result.Has + " entities=" + seen + (result.Has ? " size=" + result.Width + "x" + result.Height + " min=(" + result.MinX + "," + result.MinY + ")" : string.Empty));
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: document-open measurement had trouble (non-fatal): " + ex.Message);
            }
            finally
            {
                try { if (doc != null) doc.CloseAndDiscard(); } catch { }
                ActivateHostDocument();
            }
            return result;
        }

        private ExtentInfo MeasureViaHostClone(Database src, string contentBlockName, SheetInventory inventory)
        {
            ExtentInfo result = new ExtentInfo();
            try
            {
                using (Transaction srcTr = StartTx(src))
                using (Transaction tr = StartTx(_target))
                {
                    BlockTable hostBlocks = tr.GetObject(_target.BlockTableId, OpenMode.ForWrite) as BlockTable;
                    if (hostBlocks == null) return result;
                    string tempName = "SM_MEASURE_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    BlockTableRecord tempBlock = new BlockTableRecord();
                    tempBlock.Name = tempName;
                    ObjectId tempBlockId = hostBlocks.Add(tempBlock);
                    tr.AddNewlyCreatedDBObject(tempBlock, true);

                    ObjectId srcBlockId = ObjectId.Null;
                    try
                    {
                        BlockTable srcBlocks = srcTr.GetObject(src.BlockTableId, OpenMode.ForRead) as BlockTable;
                        if (srcBlocks != null && !string.IsNullOrEmpty(contentBlockName) && srcBlocks.Has(contentBlockName))
                        {
                            srcBlockId = srcBlocks[contentBlockName];
                        }
                    }
                    catch { }
                    if (!srcBlockId.IsNull)
                    {
                        BlockTableRecord srcBlock = srcTr.GetObject(srcBlockId, OpenMode.ForRead) as BlockTableRecord;
                        if (srcBlock != null)
                        {
                            ObjectIdCollection ids = new ObjectIdCollection();
                            foreach (ObjectId id in srcBlock)
                            {
                                try
                                {
                                    Entity candidate = srcTr.GetObject(id, OpenMode.ForRead) as Entity;
                                    if (candidate is Viewport) continue;
                                }
                                catch { }
                                ids.Add(id);
                            }
                            if (ids.Count > 0)
                            {
                                IdMapping mapping = new IdMapping();
                                _target.WblockCloneObjects(ids, tempBlockId, mapping, DuplicateRecordCloning.Ignore, true);
                                BlockTableRecord tempDef = tr.GetObject(tempBlockId, OpenMode.ForRead) as BlockTableRecord;
                                if (tempDef != null)
                                {
                                    foreach (ObjectId cid in tempDef)
                                    {
                                        Entity ce = null;
                                        try { ce = tr.GetObject(cid, OpenMode.ForRead) as Entity; } catch { }
                                        if (ce == null) continue;
                                        ExtentInfo m = MeasureEntity(tr, ce, 0, inventory);
                                        if (m.Has)
                                        {
                                            result.Add(m.MinX, m.MinY, m.MinZ);
                                            result.Add(m.MaxX, m.MaxY, m.MaxZ);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    Log.Info("DwgMerger: host-clone measure result: has=" + result.Has + (result.Has ? " size=" + result.Width + "x" + result.Height + " min=(" + result.MinX + "," + result.MinY + ")" : string.Empty));

                    try
                    {
                        BlockTableRecord tempDef2 = tr.GetObject(tempBlockId, OpenMode.ForWrite) as BlockTableRecord;
                        if (tempDef2 != null)
                        {
                            List<ObjectId> owned = new List<ObjectId>();
                            foreach (ObjectId cid in tempDef2) owned.Add(cid);
                            foreach (ObjectId cid in owned)
                            {
                                try { Entity ce = tr.GetObject(cid, OpenMode.ForWrite) as Entity; if (ce != null) ce.Erase(true); } catch { }
                            }
                            tempDef2.Erase(true);
                        }
                    }
                    catch { }

                    tr.Commit();
                    srcTr.Commit();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("DwgMerger: host-clone measurement had trouble (non-fatal): " + ex.Message);
            }
            return result;
        }

        private void CleanupMeasureBlocks()
        {
            try
            {
                using (Transaction tr = StartTx(_target))
                {
                    BlockTable blocks = tr.GetObject(_target.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (blocks == null) return;
                    List<ObjectId> temps = new List<ObjectId>();
                    foreach (ObjectId id in blocks)
                    {
                        try
                        {
                            BlockTableRecord btr = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
                            if (btr != null && !btr.IsAnonymous && !btr.IsLayout && btr.Name != null && btr.Name.StartsWith("SM_MEASURE_", StringComparison.Ordinal))
                            {
                                temps.Add(id);
                            }
                        }
                        catch { }
                    }
                    foreach (ObjectId id in temps)
                    {
                        try
                        {
                            BlockTableRecord btr = tr.GetObject(id, OpenMode.ForWrite) as BlockTableRecord;
                            if (btr == null) continue;
                            List<ObjectId> owned = new List<ObjectId>();
                            foreach (ObjectId eid in btr) owned.Add(eid);
                            foreach (ObjectId eid in owned)
                            {
                                try { Entity e = tr.GetObject(eid, OpenMode.ForWrite) as Entity; if (e != null) e.Erase(true); } catch { }
                            }
                            btr.Erase(true);
                        }
                        catch { }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex) { Log.Warn("DwgMerger: measure-block cleanup had trouble (non-fatal): " + ex.Message); }
        }

        /// <summary>
        /// Extents from raw entity geometry (endpoints, vertices, centres). Pure math
        /// on DXF data - available in any database, unlike GeometricExtents which
        /// AutoCAD 2024 refuses (eNullExtents) for Revit-exported block contents in
        /// side databases and even in temporary blocks.
        /// </summary>
        private static bool TryManualExtents(Entity entity, ExtentInfo target)
        {
            try
            {
                Line line = entity as Line;
                if (line != null)
                {
                    target.Add(line.StartPoint.X, line.StartPoint.Y, line.StartPoint.Z);
                    target.Add(line.EndPoint.X, line.EndPoint.Y, line.EndPoint.Z);
                    return true;
                }
                Polyline poly = entity as Polyline;
                if (poly != null)
                {
                    for (int i = 0; i < poly.NumberOfVertices; i++)
                    {
                        Point3d p = poly.GetPoint3dAt(i);
                        target.Add(p.X, p.Y, p.Z);
                    }
                    return poly.NumberOfVertices > 0;
                }
                Circle circle = entity as Circle;
                if (circle != null)
                {
                    AddCircleBox(target, circle.Center, circle.Radius);
                    return true;
                }
                Arc arc = entity as Arc;
                if (arc != null)
                {
                    AddCircleBox(target, arc.Center, arc.Radius);
                    return true;
                }
                Ellipse ellipse = entity as Ellipse;
                if (ellipse != null)
                {
                    AddCircleBox(target, ellipse.Center, ellipse.MajorAxis.Length);
                    return true;
                }
                DBText text = entity as DBText;
                if (text != null)
                {
                    target.Add(text.Position.X, text.Position.Y, text.Position.Z);
                    return true;
                }
                MText mtext = entity as MText;
                if (mtext != null)
                {
                    target.Add(mtext.Location.X, mtext.Location.Y, mtext.Location.Z);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void AddCircleBox(ExtentInfo target, Point3d center, double radius)
        {
            target.Add(center.X - radius, center.Y - radius, center.Z);
            target.Add(center.X + radius, center.Y + radius, center.Z);
        }

        private static void AddDistinct(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(value);
        }

        // ---------------------------------------------------------------- small helpers

        private SheetMergeOutcome OutcomeFor(SheetManifestEntry entry)
        {
            if (entry == null) return new SheetMergeOutcome();
            SheetMergeOutcome outcome;
            if (!_outcomes.TryGetValue(entry.Index, out outcome) || outcome == null)
            {
                outcome = new SheetMergeOutcome();
                outcome.SheetNumber = entry.SheetNumber;
                outcome.LayoutName = entry.LayoutName;
                _outcomes[entry.Index] = outcome;
            }
            if (entry.Warnings != null)
            {
                for (int i = 0; i < entry.Warnings.Count; i++)
                {
                    if (!outcome.Warnings.Contains(entry.Warnings[i])) outcome.Warnings.Add(entry.Warnings[i]);
                }
                entry.Warnings.Clear();
            }
            return outcome;
        }

        private SheetManifestEntry EntryByIndex(int index)
        {
            for (int i = 0; i < _manifest.Sheets.Count; i++)
            {
                if (_manifest.Sheets[i] != null && _manifest.Sheets[i].Index == index) return _manifest.Sheets[i];
            }
            return null;
        }

        private static Transaction StartTx(Database db)
        {
            return db.TransactionManager.StartTransaction();
        }

        private static PropertyInfo _isXrefProperty;
        private static bool _isXrefLookupDone;

        private static bool IsXrefBlock(BlockTableRecord btr)
        {
            try
            {
                if (!_isXrefLookupDone)
                {
                    _isXrefLookupDone = true;
                    string[] candidates = new string[] { "IsXref", "IsExternalReference", "IsAnonymouslyReferenced", "IsDependent" };
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        PropertyInfo prop = typeof(BlockTableRecord).GetProperty(candidates[i], BindingFlags.Public | BindingFlags.Instance);
                        if (prop != null && prop.PropertyType == typeof(bool))
                        {
                            _isXrefProperty = prop;
                            break;
                        }
                    }
                }
                if (_isXrefProperty == null) return false;
                object value = _isXrefProperty.GetValue(btr, null);
                return value is bool && (bool)value;
            }
            catch { return false; }
        }

        private static Database OpenReadOnly(string path)
        {
            Database db = new Database(false, true);
            db.ReadDwgFile(path, FileShare.Read, false, string.Empty);
            return db;
        }

        private ObjectId ModelSpaceId(Transaction tr)
        {
            return ModelSpaceId(tr, _target);
        }

        private static ObjectId ModelSpaceId(Transaction tr, Database db)
        {
            try
            {
                BlockTable table = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (table == null) return ObjectId.Null;
                return table["*Model_Space"];
            }
            catch { return ObjectId.Null; }
        }

        private static bool IsModelOrPaperBlock(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (string.Equals(name, "*Model_Space", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
