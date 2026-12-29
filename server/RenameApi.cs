// RenameApi.cs - script API for ScriptRename (EmpyrionScripting companion mod).
// Small public static class: Rename.RenameBlock(E, blk, "New Name")
// Works in the playfield server process (and single player client) because it
// resolves the game's internal device-name table at run time by reflection.
// It does not depend on ModApi or EmpyrionScripting assemblies, so scripts can
// reference this DLL directly.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

public static class Rename
{
    private sealed class ChainInfo
    {
        public FieldInfo[] Chain;
        public FieldInfo PosField;
        public string Error;
    }

    private static readonly Dictionary<Type, ChainInfo> Cache = new Dictionary<Type, ChainInfo>();
    private static readonly Dictionary<int, OpCode> Ops = BuildOps();

    // Renames the device at the block's position.
    // E   : script root / entity data (not used, kept for a one-call script API)
    // blk : IBlockData (or IBlock) of the device, e.g. from CsRoot.Devices(E.S, name)
    // newName : new device name; empty text clears the name
    // Returns "OK: ..." or "FAIL: <reason>".
    public static string RenameBlock(object E, object blk, string newName)
    {
        try
        {
            if (blk == null) return "FAIL: block is null";
            newName = newName ?? "";

            object block = GetBlockObject(blk);
            if (block == null) return "FAIL: no block in block data";

            // Use the parent block position for multi-block devices (same as the game).
            object parent = TryGetParent(block) ?? block;

            ChainInfo ci = GetChain(parent.GetType());
            if (ci.Error != null) return "FAIL: " + ci.Error;

            object pos = ci.PosField.GetValue(parent);
            if (pos == null) return "FAIL: cannot read the block position";

            object table = parent;
            for (int i = 0; i < ci.Chain.Length; i++)
            {
                if (table == null) return "FAIL: name table link " + i + " is null";
                table = ci.Chain[i].GetValue(table);
            }
            if (table == null) return "FAIL: name table is null";

            string detail;
            if (!SetName(table, pos, newName, out detail)) return "FAIL: " + detail;

            string readBack = ReadCustomName(parent, blk);
            if (readBack != null && readBack != newName)
                return "FAIL: read back '" + readBack + "' after setting '" + newName + "'";

            return "OK: '" + newName + "'";
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            return "FAIL: " + inner.GetType().Name + ": " + inner.Message;
        }
    }

    private static object GetBlockObject(object blk)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            MethodInfo m = blk.GetType().GetMethod("GetBlock", flags, null, Type.EmptyTypes, null);
            if (m != null)
            {
                object b = m.Invoke(blk, null);
                if (b != null) return b;
            }
        }
        catch (Exception) { }
        try
        {
            FieldInfo f = blk.GetType().GetField("_block", flags);
            if (f != null)
            {
                object b = f.GetValue(blk);
                if (b != null) return b;
            }
        }
        catch (Exception) { }
        // Already an IBlock (BlockBridge)
        if (blk.GetType().GetProperty("CustomName", flags) != null) return blk;
        return null;
    }

    private static object TryGetParent(object block)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            PropertyInfo p = block.GetType().GetProperty("ParentBlock", flags);
            if (p == null) return null;
            return p.GetValue(block, null);
        }
        catch (Exception) { return null; }
    }

    private static string ReadCustomName(object parent, object blk)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            PropertyInfo p = parent.GetType().GetProperty("CustomName", flags);
            if (p != null) return p.GetValue(parent, null) as string;
        }
        catch (Exception) { }
        try
        {
            if (blk != null)
            {
                PropertyInfo p = blk.GetType().GetProperty("CustomName", flags);
                if (p != null) return p.GetValue(blk, null) as string;
            }
        }
        catch (Exception) { }
        return null;
    }

    // Reads the block's CustomName getter IL to find the real field chain:
    //   BlockBridge.ecc -> <structure> -> ... -> <name table>
    // and the block position field. Works for both client and playfield server
    // builds even when type and field names change.
    private static ChainInfo GetChain(Type blockType)
    {
        ChainInfo ci;
        if (Cache.TryGetValue(blockType, out ci)) return ci;

        ci = new ChainInfo();
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            PropertyInfo prop = blockType.GetProperty("CustomName", flags);
            MethodInfo getter = prop != null ? prop.GetGetMethod(true) : null;
            if (getter == null)
            {
                getter = blockType.GetMethod("get_CustomName", flags);
            }
            if (getter == null)
            {
                ci.Error = "CustomName getter not found on " + blockType.FullName;
                Cache[blockType] = ci;
                return ci;
            }

            MethodBody body = getter.GetMethodBody();
            byte[] il = body != null ? body.GetILAsByteArray() : null;
            if (il == null)
            {
                ci.Error = "CustomName getter has no IL body";
                Cache[blockType] = ci;
                return ci;
            }

            Type[] typeArgs = blockType.IsGenericType ? blockType.GetGenericArguments() : null;
            Type[] methodArgs = getter.IsGenericMethod ? getter.GetGenericArguments() : null;
            List<FieldInfo> fields = new List<FieldInfo>();

            int i = 0;
            while (i < il.Length)
            {
                int b = il[i];
                int key = b;
                if (b == 0xFE)
                {
                    if (i + 1 >= il.Length) break;
                    key = 0xFE00 | il[i + 1];
                    i += 2;
                }
                else i++;

                OpCode op;
                if (!Ops.TryGetValue(key, out op)) break;

                int size;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: size = 0; break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: size = 1; break;
                    case OperandType.InlineVar: size = 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: size = 8; break;
                    case OperandType.InlineSwitch:
                        if (i + 4 > il.Length) { i = il.Length; continue; }
                        size = 4 + 4 * BitConverter.ToInt32(il, i);
                        break;
                    default: size = 4; break;
                }
                if (i + size > il.Length) break;

                if (op.Value == OpCodes.Ldfld.Value && op.Size == OpCodes.Ldfld.Size)
                {
                    int token = BitConverter.ToInt32(il, i);
                    FieldInfo f = getter.Module.ResolveField(token, typeArgs, methodArgs);
                    if (f != null) fields.Add(f);
                }
                i += size;
            }

            if (fields.Count < 2)
            {
                ci.Error = "CustomName getter: name table field chain not found (" + fields.Count + " fields)";
                Cache[blockType] = ci;
                return ci;
            }

            ci.PosField = fields[fields.Count - 1];
            ci.Chain = fields.GetRange(0, fields.Count - 1).ToArray();
        }
        catch (Exception ex)
        {
            ci.Error = "resolve name table chain: " + ex.Message;
        }
        Cache[blockType] = ci;
        return ci;
    }

    private static bool SetName(object table, object pos, string newName, out string detail)
    {
        detail = "";
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type posType = pos.GetType();

        // 1) Game's own setter for an existing entry: (Vector3i, string) -> bool.
        foreach (MethodInfo m in table.GetType().GetMethods(flags))
        {
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == 2 && ps[0].ParameterType == posType &&
                ps[1].ParameterType == typeof(string) && m.ReturnType == typeof(bool))
            {
                try
                {
                    object r = m.Invoke(table, new object[] { pos, newName });
                    if (r is bool && (bool)r) return true;
                }
                catch (Exception) { }
                break;
            }
        }

        // 2) Find the groups list: List<T> where T has the positions/names lists.
        FieldInfo groupsField = null;
        Type groupType = null;
        foreach (FieldInfo f in table.GetType().GetFields(flags))
        {
            if (!f.FieldType.IsGenericType) continue;
            if (f.FieldType.GetGenericTypeDefinition() != typeof(List<>)) continue;
            Type arg = f.FieldType.GetGenericArguments()[0];
            if (HasGroupShape(arg, posType))
            {
                groupsField = f;
                groupType = arg;
                break;
            }
        }
        if (groupsField == null)
        {
            detail = "device name groups list not found in " + table.GetType().FullName;
            return false;
        }

        IList groups = groupsField.GetValue(table) as IList;
        if (groups == null)
        {
            detail = "device name groups list is null";
            return false;
        }

        foreach (object group in groups)
        {
            IList positions;
            IList names;
            if (!GetGroupLists(group, posType, out positions, out names)) continue;
            int count = Math.Min(positions.Count, names.Count);
            for (int i = 0; i < count; i++)
            {
                if (object.Equals(positions[i], pos))
                {
                    names[i] = newName;
                    return true;
                }
            }
        }

        // 3) No entry yet: add to the default (empty-name) group, else the first group.
        object target = null;
        foreach (object group in groups)
        {
            if (GetGroupName(group) == "")
            {
                target = group;
                break;
            }
        }
        if (target == null && groups.Count > 0) target = groups[0];
        if (target == null)
        {
            try { target = Activator.CreateInstance(groupType, new object[] { "" }); }
            catch (Exception) { target = Activator.CreateInstance(groupType); }
            FieldInfo nameField = groupType.GetField(GroupNameFieldName(groupType), flags);
            if (nameField != null && nameField.GetValue(target) == null) nameField.SetValue(target, "");
            groups.Add(target);
        }

        IList p2;
        IList n2;
        HashSetFieldInfo hf;
        if (!GetGroupParts(target, posType, out p2, out n2, out hf))
        {
            detail = "cannot read name lists of group";
            return false;
        }
        p2.Add(pos);
        n2.Add(newName);
        if (hf != null && hf.Field != null)
        {
            object set = hf.Field.GetValue(target);
            if (set != null)
            {
                MethodInfo add = set.GetType().GetMethod("Add", new Type[] { posType });
                if (add != null) add.Invoke(set, new object[] { pos });
            }
        }
        return true;
    }

    private sealed class HashSetFieldInfo { public FieldInfo Field; }

    private static bool HasGroupShape(Type groupType, Type posType)
    {
        IList p, n; HashSetFieldInfo h;
        return GetGroupParts(groupType, posType, out p, out n, out h) || GroupShapeFields(groupType, posType) != null;
    }

    private static List<FieldInfo> GroupShapeFields(Type groupType, Type posType)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        FieldInfo posField = null, nameField = null, strField = null;
        foreach (FieldInfo f in groupType.GetFields(flags))
        {
            if (f.FieldType == typeof(string)) { if (strField == null) strField = f; }
            else if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>))
            {
                Type a = f.FieldType.GetGenericArguments()[0];
                if (a == posType) posField = f;
                else if (a == typeof(string)) nameField = f;
            }
        }
        if (posField == null || nameField == null || strField == null) return null;
        return new List<FieldInfo> { posField, nameField, strField };
    }

    private static string GroupNameFieldName(Type groupType)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (FieldInfo f in groupType.GetFields(flags))
            if (f.FieldType == typeof(string)) return f.Name;
        return null;
    }

    private static bool GetGroupParts(object group, Type posType, out IList positions, out IList names, out HashSetFieldInfo hash)
    {
        positions = null; names = null; hash = new HashSetFieldInfo();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (FieldInfo f in group.GetType().GetFields(flags))
        {
            if (!f.FieldType.IsGenericType) continue;
            Type def = f.FieldType.GetGenericTypeDefinition();
            Type arg = f.FieldType.GetGenericArguments()[0];
            if (def == typeof(List<>))
            {
                if (arg == posType) positions = f.GetValue(group) as IList;
                else if (arg == typeof(string)) names = f.GetValue(group) as IList;
            }
            else if (def == typeof(HashSet<>) && arg == posType)
            {
                hash.Field = f;
            }
        }
        return positions != null && names != null;
    }

    private static bool GetGroupLists(object group, Type posType, out IList positions, out IList names)
    {
        HashSetFieldInfo h;
        return GetGroupParts(group, posType, out positions, out names, out h);
    }

    private static string GetGroupName(object group)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (FieldInfo f in group.GetType().GetFields(flags))
            if (f.FieldType == typeof(string)) return f.GetValue(group) as string;
        return null;
    }

    private static Dictionary<int, OpCode> BuildOps()
    {
        Dictionary<int, OpCode> d = new Dictionary<int, OpCode>();
        foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (f.FieldType != typeof(OpCode)) continue;
            OpCode op = (OpCode)f.GetValue(null);
            int key = op.Size == 1 ? (op.Value & 0xFF) : (0xFE00 | (op.Value & 0xFF));
            d[key] = op;
        }
        return d;
    }
}
