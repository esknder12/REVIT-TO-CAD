using Autodesk.Revit.DB;

namespace SheetMerge.Revit.Shared
{
    /// <summary>
    /// ElementId conversion that compiles on every supported Revit version.
    /// Revit 2025 replaced ElementId.IntegerValue (int) with ElementId.Value (long);
    /// the Revit2025+ projects define REVIT2025_PLUS.
    /// </summary>
    public static class ElementIdHelper
    {
        public static long ToInt64(ElementId id)
        {
            if (id == null) return -1;
#if REVIT2025_PLUS
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId FromInt64(long value)
        {
#if REVIT2025_PLUS
            return new ElementId(value);
#else
            return new ElementId((int)value);
#endif
        }

        public static bool IsValid(ElementId id)
        {
            if (id == null) return false;
            return id != ElementId.InvalidElementId;
        }
    }
}
