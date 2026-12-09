using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Xunit;

namespace UnityRift.Tests.Fixtures
{
    // Shapes taken from Olden Era's BhBattleTimelineHelper, which failed with "Failed to resolve TKey".
    [Serializable]
    public class KeyValuePairGeneric<TKey, TValue>
    {
        public TKey key;
        public TValue value;
    }

    [Serializable]
    public class Wrapper<T>
    {
        public List<T> items;
        public KeyValuePairGeneric<T, int> pair;
    }

    public class TimelineHelperLike
    {
        public int before;
        public KeyValuePairGeneric<string, float> pair;
        public List<KeyValuePairGeneric<int, string>> list;
        public Wrapper<string> nested;
        public int after;
    }

    // Converted as an open generic, its T field has nothing to resolve to: the same "Failed to resolve T" failure.
    public class WithUnresolvableField<T>
    {
        public int before;
        public List<T> broken;
        public int after;
    }
}

namespace UnityRift.Tests
{
    public class TypeDefinitionConverterTests
    {
        private const string NL = "\n";

        private static List<TypeTreeNode> Convert(string typeName, string unityVersion = "6000.0.66f1")
        {
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(AppContext.BaseDirectory);
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
            var module = ModuleDefinition.ReadModule(typeof(TypeDefinitionConverterTests).Assembly.Location, new ReaderParameters { AssemblyResolver = resolver });
            var typeDef = module.GetType(typeName);
            Assert.NotNull(typeDef);
            Assert.True(UnityVersion.TryParse(unityVersion, out var version));
            return new TypeDefinitionConverter(typeDef, new SerializedTypeHelper(version), 1).ConvertToTypeTreeNodes();
        }

        private static string Dump(IEnumerable<TypeTreeNode> nodes) =>
            string.Join(NL, nodes.Select(n => new string(' ', n.m_Level) + n.m_Type + " " + n.m_Name));

        [Fact]
        public void GenericCollectionElements_ResolveTheirArguments()
        {
            // List<KeyValuePairGeneric<int, string>>: used to throw "Failed to resolve TKey" (the element type lost its
            // generic arguments when its fields were converted).
            var dump = Dump(Convert("UnityRift.Tests.Fixtures.TimelineHelperLike", "2019.4.12f1"));
            Assert.Contains(string.Join(NL, "   KeyValuePairGeneric`2 data", "    SInt32 key", "    string value"), dump);
        }

        [Fact]
        public void GenericFields_AreSerializedFromUnity2020_1()
        {
            var dump = Dump(Convert("UnityRift.Tests.Fixtures.TimelineHelperLike"));
            Assert.Equal(string.Join(NL,
                " SInt32 before",
                " KeyValuePairGeneric`2 pair",
                "  string key",
                "   Array Array",
                "    int size",
                "    char data",
                "  float value",
                " List`1 list",
                "  Array Array",
                "   int size",
                "   KeyValuePairGeneric`2 data",
                "    SInt32 key",
                "    string value",
                "     Array Array",
                "      int size",
                "      char data",
                " Wrapper`1 nested",
                "  List`1 items",
                "   Array Array",
                "    int size",
                "    string data",
                "     Array Array",
                "      int size",
                "      char data",
                "  KeyValuePairGeneric`2 pair",
                "   string key",
                "    Array Array",
                "     int size",
                "     char data",
                "   SInt32 value",
                " SInt32 after"), dump);
        }

        [Fact]
        public void GenericFields_AreSkippedBeforeUnity2020_1()
        {
            var names = Convert("UnityRift.Tests.Fixtures.TimelineHelperLike", "2019.4.12f1").Where(n => n.m_Level == 1).Select(n => n.m_Name);
            Assert.Equal(new[] { "before", "list", "after" }, names);
        }

        [Fact]
        public void UnresolvableField_KeepsTheFieldsBeforeIt()
        {
            using var log = new CapturingLogger();
            var names = Convert("UnityRift.Tests.Fixtures.WithUnresolvableField`1").Select(n => n.m_Name).ToList();
            Assert.Contains(log.Messages, m => m.Level == LoggerEvent.Warning && m.Message.Contains("Failed to resolve T"));
            Assert.Contains("before", names);
            // Fields are read in order, so nothing after the broken one may be described.
            Assert.DoesNotContain("broken", names);
            Assert.DoesNotContain("after", names);
        }
    }
}
