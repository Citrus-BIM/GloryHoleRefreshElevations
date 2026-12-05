using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;

namespace GloryHoleRefreshElevations
{
    public class HolesSelectionFilter : ISelectionFilter
    {
        private readonly Guid gh_FamilyCode = new Guid("40bbbf16-4b6a-45e8-9896-620bb448db96");

        private readonly HashSet<string> validFamilies = new HashSet<string>
        {
            "Пересечение_Стена_Прямоугольное",
            "Пересечение_Стена_Круглое",
            "Пересечение_Плита_Прямоугольное",
            "Пересечение_Плита_Круглое",
            "Отверстие_Стена_Прямоугольное",
            "Отверстие_Стена_Круглое",
            "Отверстие_Плита_Прямоугольное",
            "Отверстие_Плита_Круглое",
            "Гильза_Стена",
            "Гильза_Плита"
        };

        private readonly HashSet<string> validCodes = new HashSet<string>
        {
            "111", "112", "113", "114", "115", "116",
            "121", "122", "123", "124",
            "126", "221", "222", "223", "224"
        };

        public bool AllowElement(Element elem)
        {
            if (!(elem is FamilyInstance instance) || instance.Symbol?.Family == null)
                return false;

            string? familyName = instance.Symbol.Family.Name;
            if (IsCategory(elem, BuiltInCategory.OST_GenericModel))
            {
                if (!string.IsNullOrWhiteSpace(familyName) && validFamilies.Contains(familyName))
                    return true;

                string? familyCode = instance.Symbol.get_Parameter(gh_FamilyCode)?.AsString()?.Trim();
                if (!string.IsNullOrEmpty(familyCode) && validCodes.Contains(familyCode!))
                    return true;
            }

            if (IsCategory(elem, BuiltInCategory.OST_Windows))
            {
                if (!string.IsNullOrWhiteSpace(familyName) && OpeningRebindingRules.IsWindowFamily(familyName))
                    return true;
            }

            return false;
        }

        private static bool IsCategory(Element element, BuiltInCategory builtInCategory)
        {
            ElementId? categoryId = element?.Category?.Id;
            return categoryId != null && categoryId.Equals(new ElementId(builtInCategory));
        }

        public bool AllowReference(Reference reference, XYZ position) => false;
    }
}
