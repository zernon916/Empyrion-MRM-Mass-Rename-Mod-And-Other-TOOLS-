using System;
using System.Linq;
using System.Reflection;
using Eleon.Modding;

namespace ScriptRename
{
    // Follow the control panel's name-change dispatch on the game main thread.
    internal static class NativeDeviceNames
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static object FieldOfType(object value, string typeName)
        {
            if (value == null) return null;
            for (Type t = value.GetType(); t != null; t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(Instance | BindingFlags.DeclaredOnly))
                    if (f.FieldType.Name == typeName) return f.GetValue(value);
            return null;
        }

        internal static string Submit(IBlock block, string name)
        {
            try
            {
                object cluster = FieldOfType(block, "EntityChunkCluster");
                object memory = FieldOfType(cluster, "MemoryCollection");
                object view = FieldOfType(memory, "ViewHelper");
                object data = FieldOfType(cluster, "TextFileDictionary");
                if (cluster == null || memory == null || view == null || data == null)
                    return "FAIL: game control-panel data unavailable";

                Type controller = Type.GetType("Assembly-CSharp.ToolbarConverterOptionsAttribute, Assembly-CSharp", false);
                if (controller == null) return "FAIL: native control-panel controller unavailable";
                object instance = controller.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => f.FieldType == controller).Select(f => f.GetValue(null)).FirstOrDefault(v => v != null);
                MethodInfo dispatch = controller.GetMethods(Instance | BindingFlags.DeclaredOnly).FirstOrDefault(m => {
                    var p = m.GetParameters();
                    return m.Name == "TestNode" && p.Length == 5 && p[0].ParameterType.IsInstanceOfType(data)
                        && p[1].ParameterType == typeof(int) && p[2].ParameterType.IsInstanceOfType(view)
                        && p[3].ParameterType.IsEnum && p[4].ParameterType == typeof(int);
                });
                MethodInfo clusterId = memory.GetType().GetMethod("get_ClusterIdx", Instance);
                MethodInfo dataId = data.GetType().GetMethod("SaveResource", Instance);
                if (instance == null || dispatch == null || clusterId == null || dataId == null)
                    return "FAIL: native control-panel update unavailable";
                int id = (int)clusterId.Invoke(memory, null);
                int ownerId = (int)dataId.Invoke(data, null);
                object nameFlag = Enum.ToObject(dispatch.GetParameters()[3].ParameterType, 1);
                string previous = block.CustomName ?? "";
                string result = global::Rename.RenameBlock(null, block, name);
                if (!result.StartsWith("OK", StringComparison.Ordinal)) return result;
                try { dispatch.Invoke(instance, new object[] { data, id, view, nameFlag, ownerId }); }
                catch
                {
                    global::Rename.RenameBlock(null, block, previous);
                    throw;
                }
                return "SUBMITTED: native control-panel update; verify after reopening the panel";
            }
            catch (Exception ex) { return "FAIL: native update: " + (ex.InnerException ?? ex).Message; }
        }
    }
}
