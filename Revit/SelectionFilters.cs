using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI.Selection;

namespace CableRoute.Revit
{
    /// <summary>Allows selecting cable trays, cable tray fittings, or electrical/MEP equipment.</summary>
    public sealed class EndpointSelectionFilter : ISelectionFilter
    {
        public bool AllowElement(Element elem)
        {
            if (elem == null || elem.Category == null) return false;
            if (elem is CableTray) return true;

            int catId = elem.Category.Id.IntegerValue;
            return catId == (int)BuiltInCategory.OST_CableTray
                || catId == (int)BuiltInCategory.OST_CableTrayFitting
                || catId == (int)BuiltInCategory.OST_ElectricalEquipment
                || catId == (int)BuiltInCategory.OST_ElectricalFixtures
                || catId == (int)BuiltInCategory.OST_LightingFixtures
                || catId == (int)BuiltInCategory.OST_MechanicalEquipment
                || catId == (int)BuiltInCategory.OST_FireAlarmDevices
                || catId == (int)BuiltInCategory.OST_SecurityDevices
                || catId == (int)BuiltInCategory.OST_CommunicationDevices
                || catId == (int)BuiltInCategory.OST_DataDevices
                || catId == (int)BuiltInCategory.OST_TelephoneDevices
                || catId == (int)BuiltInCategory.OST_NurseCallDevices
                || catId == (int)BuiltInCategory.OST_SpecialityEquipment;
        }

        public bool AllowReference(Reference reference, XYZ position) => true;
    }

    /// <summary>Allows selecting only cable trays and cable tray fittings (for waypoints).</summary>
    public sealed class TrayOnlySelectionFilter : ISelectionFilter
    {
        public bool AllowElement(Element elem)
        {
            if (elem == null || elem.Category == null) return false;
            if (elem is CableTray) return true;

            int catId = elem.Category.Id.IntegerValue;
            return catId == (int)BuiltInCategory.OST_CableTray
                || catId == (int)BuiltInCategory.OST_CableTrayFitting;
        }

        public bool AllowReference(Reference reference, XYZ position) => true;
    }
}
