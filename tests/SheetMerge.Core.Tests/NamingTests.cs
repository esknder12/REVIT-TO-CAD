using System;
using System.Collections.Generic;
using SheetMerge.Core;
using Xunit;

namespace SheetMerge.Core.Tests
{
    public class NamingTests
    {
        [Fact]
        public void LayoutName_ReplacesAutoCadForbiddenCharacters()
        {
            bool changed;
            string name = NameRules.SanitizeLayoutName("Level 01: Plan <A>/B?*|,;=\\\"", out changed);
            Assert.True(changed);
            Assert.DoesNotContain(":", name);
            Assert.DoesNotContain("<", name);
            Assert.DoesNotContain("/", name);
            Assert.DoesNotContain("?", name);
            Assert.DoesNotContain("*", name);
            Assert.DoesNotContain("|", name);
            Assert.DoesNotContain(",", name);
            Assert.DoesNotContain("=", name);
            Assert.DoesNotContain(";", name);
        }

        [Fact]
        public void LayoutName_KeepsNormalSheetNamesUntouched()
        {
            bool changed;
            string name = NameRules.SanitizeLayoutName("Ground Floor Plan", out changed);
            Assert.False(changed);
            Assert.Equal("Ground Floor Plan", name);
        }

        [Fact]
        public void LayoutName_ReservedNamesGetSuffix()
        {
            bool changed;
            Assert.Equal("Model Sheet", NameRules.SanitizeLayoutName("Model", out changed));
            Assert.Equal("Layout Sheet", NameRules.SanitizeLayoutName("Layout", out changed));
        }

        [Fact]
        public void LayoutName_DuplicatesGetNumericSuffix()
        {
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Assert.Equal("Plan", NameRules.MakeUniqueLayoutName("Plan", used));
            Assert.Equal("Plan (2)", NameRules.MakeUniqueLayoutName("Plan", used));
            Assert.Equal("Plan (3)", NameRules.MakeUniqueLayoutName("Plan", used));
            Assert.Equal("plan (4)", NameRules.MakeUniqueLayoutName("plan", used));
        }

        [Fact]
        public void FileNameTemplate_ExpandsTokensAndSanitises()
        {
            string name = NameRules.ApplyFileNameTemplate(
                "{project}_{preset}_{date}_{count}.dwg", "Civic:Center?", "IFC Tender", new DateTime(2026, 12, 29), 14);
            Assert.Equal("Civic-Center-_IFC Tender_2026-12-29_14", name);
        }

        [Fact]
        public void Discipline_MapsSheetNumberPrefixes()
        {
            string key, label;
            NameRules.DisciplineOf("A-101", out key, out label); Assert.Equal("Architecture", key);
            NameRules.DisciplineOf("S-201", out key, out label); Assert.Equal("Structure", key);
            NameRules.DisciplineOf("M-101", out key, out label); Assert.Equal("MEP", key);
            NameRules.DisciplineOf("E-102", out key, out label); Assert.Equal("MEP", key);
            NameRules.DisciplineOf("P-301", out key, out label); Assert.Equal("MEP", key);
            NameRules.DisciplineOf("X-1", out key, out label); Assert.Equal("Other", key);
        }
    }
}
