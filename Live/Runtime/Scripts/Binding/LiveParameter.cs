using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;

namespace Oxipital.Live
{
    public enum LiveKind { Float, Int, Bool, Enum, Vector2, Vector3, Vector4, Color, String, Gradient, Curve, Trigger }

    /// <summary>
    /// How to read and write one member (field, property or method) of a type: delegates compiled once per member,
    /// so reading or writing a value every frame costs no reflection and no allocation. Numeric kinds read and write
    /// through a float array (a Vector3 is 3 consecutive floats, a Color 4); the others through object.
    /// </summary>
    public sealed class LiveAccessor
    {
        public string name;
        public LiveKind kind;
        public int dims;              // floats per value, 0 for String / Gradient / Curve / Trigger
        public bool readOnly;
        public bool hasRange;
        public float min, max;
        public string description;
        public Type valueType;
        public string[] enumNames;
        public int[] enumValues;
        /// <summary>Name of a list of allowed strings the server sends apart (LISTS), e.g. "balletNames" for a field
        /// marked [BalletName] (Oxipital Core): the console shows a dropdown.</summary>
        public string optionsList;
        /// <summary>The [Header] the field is under in the Inspector (OXI_HEADER): the console's section.</summary>
        public string header;
        public bool isTransform;      // member of the Transform pseudo-component

        public Action<object, float[], int> read;
        public Action<object, float[], int> write;
        public Func<object, object> readObject;
        public Action<object, object> writeObject;
        public Action<object> invoke;

        public bool IsNumeric => dims > 0;
        /// <summary>Switches at once in a preset transition instead of being interpolated.</summary>
        public bool IsDiscrete => kind == LiveKind.Bool || kind == LiveKind.Enum || dims == 0;

        static readonly Dictionary<MemberInfo, LiveAccessor> cache = new Dictionary<MemberInfo, LiveAccessor>();
        static bool warnedCompile;

        public static LiveKind? KindOf(Type t)
        {
            if (t == typeof(float) || t == typeof(double)) return LiveKind.Float;
            if (t == typeof(int)) return LiveKind.Int;
            if (t == typeof(bool)) return LiveKind.Bool;
            if (t.IsEnum) return LiveKind.Enum;
            if (t == typeof(Vector2)) return LiveKind.Vector2;
            if (t == typeof(Vector3)) return LiveKind.Vector3;
            if (t == typeof(Vector4)) return LiveKind.Vector4;
            if (t == typeof(Color)) return LiveKind.Color;
            if (t == typeof(string)) return LiveKind.String;
            if (t == typeof(Gradient)) return LiveKind.Gradient;
            if (t == typeof(AnimationCurve)) return LiveKind.Curve;
            return null;
        }

        public static int DimsOf(LiveKind kind)
        {
            switch (kind)
            {
                case LiveKind.Float: case LiveKind.Int: case LiveKind.Bool: case LiveKind.Enum: return 1;
                case LiveKind.Vector2: return 2;
                case LiveKind.Vector3: return 3;
                case LiveKind.Vector4: case LiveKind.Color: return 4;
                default: return 0;
            }
        }

        public static LiveAccessor ForField(FieldInfo field)
        {
            if (cache.TryGetValue(field, out LiveAccessor a)) return a;
            a = Create(field, field.Name, field.FieldType, field.IsInitOnly || field.IsLiteral);
            cache[field] = a;
            return a;
        }

        public static LiveAccessor ForProperty(PropertyInfo property, string name, bool isTransform)
        {
            if (cache.TryGetValue(property, out LiveAccessor a)) return a;
            a = Create(property, name, property.PropertyType, !property.CanWrite);
            if (a != null) a.isTransform = isTransform;
            cache[property] = a;
            return a;
        }

        public static LiveAccessor ForMethod(MethodInfo method)
        {
            if (cache.TryGetValue(method, out LiveAccessor a)) return a;
            a = new LiveAccessor { name = method.Name, kind = LiveKind.Trigger, readOnly = false };
            try
            {
                ParameterExpression o = Expression.Parameter(typeof(object), "o");
                a.invoke = Expression.Lambda<Action<object>>(Expression.Call(Expression.Convert(o, method.DeclaringType), method), o).Compile();
            }
            catch (Exception)
            {
                a.invoke = target => method.Invoke(target, null);
            }
            cache[method] = a;
            return a;
        }

        static LiveAccessor Create(MemberInfo member, string name, Type type, bool readOnly)
        {
            LiveKind? kind = KindOf(type);
            if (kind == null) return null;
            var a = new LiveAccessor
            {
                name = name,
                kind = kind.Value,
                dims = DimsOf(kind.Value),
                readOnly = readOnly,
                valueType = type,
            };

            RangeAttribute range = member.GetCustomAttribute<RangeAttribute>();
            if (range != null) { a.hasRange = true; a.min = range.min; a.max = range.max; }
            TooltipAttribute tooltip = member.GetCustomAttribute<TooltipAttribute>();
            if (tooltip != null) a.description = tooltip.tooltip;
            if (type == typeof(string))
                foreach (object attribute in member.GetCustomAttributes(true))
                {
                    string attributeName = attribute.GetType().Name;
                    if (attributeName == "BalletNameAttribute") a.optionsList = "balletNames";
                    else if (attributeName == "NdiSourceNameAttribute") a.optionsList = "ndiSources";
                }
            // A float marked [WholeNumber] (Oxipital Core, e.g. BaseManager.count) is shown and set as an int; it stays a float
            if (type == typeof(float))
                foreach (object attribute in member.GetCustomAttributes(true))
                {
                    string attributeName = attribute.GetType().Name;
                    if (attributeName == "WholeNumberAttribute") a.kind = LiveKind.Int;
                    // [Choices("A", "B"...)] (Oxipital Core): a float the console shows as a list, value = index
                    else if (attributeName == "ChoicesAttribute" && attribute.GetType().GetField("names")?.GetValue(attribute) is string[] names)
                    {
                        a.kind = LiveKind.Enum;
                        a.enumNames = names;
                        a.enumValues = new int[names.Length];
                        for (int i = 0; i < names.Length; i++) a.enumValues[i] = i;
                    }
                }
            if (type.IsEnum)
            {
                a.enumNames = Enum.GetNames(type);
                a.enumValues = new int[a.enumNames.Length];
                Array values = Enum.GetValues(type);
                for (int i = 0; i < values.Length; i++) a.enumValues[i] = Convert.ToInt32(values.GetValue(i));
            }

            try
            {
                Compile(a, member, type);
            }
            catch (Exception e)
            {
                if (!warnedCompile)
                {
                    warnedCompile = true;
                    Debug.LogWarning("Oxipital Live: accessors could not be compiled (" + e.Message + "), reflection is used (slower, allocates)");
                }
                Reflect(a, member, type);
            }
            return a;
        }

        static Expression Member(Expression target, MemberInfo member)
        {
            Expression typed = Expression.Convert(target, member.DeclaringType);
            return member is FieldInfo f ? Expression.Field(typed, f) : (Expression)Expression.Property(typed, (PropertyInfo)member);
        }

        static void Compile(LiveAccessor a, MemberInfo member, Type type)
        {
            ParameterExpression o = Expression.Parameter(typeof(object), "o");

            if (a.dims == 0)
            {
                a.readObject = Expression.Lambda<Func<object, object>>(Expression.Convert(Member(o, member), typeof(object)), o).Compile();
                if (!a.readOnly)
                {
                    ParameterExpression v = Expression.Parameter(typeof(object), "v");
                    a.writeObject = Expression.Lambda<Action<object, object>>(
                        Expression.Assign(Member(o, member), Expression.Convert(v, type)), o, v).Compile();
                }
                return;
            }

            ParameterExpression arr = Expression.Parameter(typeof(float[]), "a");
            ParameterExpression idx = Expression.Parameter(typeof(int), "i");
            Expression Elem(int k) => Expression.ArrayAccess(arr, k == 0 ? (Expression)idx : Expression.Add(idx, Expression.Constant(k)));
            MethodInfo round = typeof(Mathf).GetMethod(nameof(Mathf.RoundToInt), new[] { typeof(float) });

            // Read: member -> floats
            var readBody = new List<Expression>();
            ParameterExpression value = Expression.Variable(type, "value");
            readBody.Add(Expression.Assign(value, Member(o, member)));
            string[] comps = Components(a.kind);
            switch (a.kind)
            {
                case LiveKind.Float:
                    readBody.Add(Expression.Assign(Elem(0), type == typeof(float) ? (Expression)value : Expression.Convert(value, typeof(float))));
                    break;
                case LiveKind.Int:
                    readBody.Add(Expression.Assign(Elem(0), Expression.Convert(value, typeof(float))));
                    break;
                case LiveKind.Bool:
                    readBody.Add(Expression.Assign(Elem(0), Expression.Condition(value, Expression.Constant(1f), Expression.Constant(0f))));
                    break;
                case LiveKind.Enum:
                    readBody.Add(Expression.Assign(Elem(0), Expression.Convert(Expression.Convert(value, typeof(int)), typeof(float))));
                    break;
                default:
                    for (int k = 0; k < comps.Length; k++) readBody.Add(Expression.Assign(Elem(k), Expression.Field(value, comps[k])));
                    break;
            }
            a.read = Expression.Lambda<Action<object, float[], int>>(Expression.Block(new[] { value }, readBody), o, arr, idx).Compile();

            if (a.readOnly) return;

            // Write: floats -> member
            Expression newValue;
            switch (a.kind)
            {
                case LiveKind.Float:
                    newValue = type == typeof(float) ? Elem(0) : Expression.Convert(Elem(0), type);
                    break;
                case LiveKind.Int:
                    newValue = type == typeof(int) ? (Expression)Expression.Call(round, Elem(0)) : Expression.Convert(Expression.Call(round, Elem(0)), type);
                    break;
                case LiveKind.Bool:
                    newValue = Expression.GreaterThanOrEqual(Elem(0), Expression.Constant(0.5f));
                    break;
                case LiveKind.Enum:
                    newValue = Expression.Convert(Expression.Call(round, Elem(0)), type);
                    break;
                default:
                    var args = new Expression[comps.Length];
                    var argTypes = new Type[comps.Length];
                    for (int k = 0; k < comps.Length; k++) { args[k] = Elem(k); argTypes[k] = typeof(float); }
                    newValue = Expression.New(type.GetConstructor(argTypes), args);
                    break;
            }
            a.write = Expression.Lambda<Action<object, float[], int>>(Expression.Assign(Member(o, member), newValue), o, arr, idx).Compile();
        }

        static string[] Components(LiveKind kind)
        {
            switch (kind)
            {
                case LiveKind.Vector2: return new[] { "x", "y" };
                case LiveKind.Vector3: return new[] { "x", "y", "z" };
                case LiveKind.Vector4: return new[] { "x", "y", "z", "w" };
                case LiveKind.Color: return new[] { "r", "g", "b", "a" };
                default: return new string[0];
            }
        }

        // Fallback when Expression.Compile is not available (IL2CPP without the interpreter): boxes every value
        static void Reflect(LiveAccessor a, MemberInfo member, Type type)
        {
            Func<object, object> get = member is FieldInfo f ? (Func<object, object>)f.GetValue : ((PropertyInfo)member).GetValue;
            Action<object, object> set = null;
            if (!a.readOnly) set = member is FieldInfo f2 ? (Action<object, object>)f2.SetValue : ((PropertyInfo)member).SetValue;

            if (a.dims == 0)
            {
                a.readObject = get;
                a.writeObject = set;
                return;
            }
            a.read = (o, arr, i) => ToFloats(get(o), arr, i);
            if (set != null) a.write = (o, arr, i) => set(o, FromFloats(a.kind, type, arr, i));
        }

        static void ToFloats(object v, float[] a, int i)
        {
            switch (v)
            {
                case float f: a[i] = f; break;
                case double d: a[i] = (float)d; break;
                case int n: a[i] = n; break;
                case bool b: a[i] = b ? 1 : 0; break;
                case Enum e: a[i] = Convert.ToInt32(e); break;
                case Vector2 v2: a[i] = v2.x; a[i + 1] = v2.y; break;
                case Vector3 v3: a[i] = v3.x; a[i + 1] = v3.y; a[i + 2] = v3.z; break;
                case Vector4 v4: a[i] = v4.x; a[i + 1] = v4.y; a[i + 2] = v4.z; a[i + 3] = v4.w; break;
                case Color c: a[i] = c.r; a[i + 1] = c.g; a[i + 2] = c.b; a[i + 3] = c.a; break;
            }
        }

        static object FromFloats(LiveKind kind, Type type, float[] a, int i)
        {
            switch (kind)
            {
                case LiveKind.Float: return type == typeof(double) ? (object)(double)a[i] : a[i];
                case LiveKind.Int: return type == typeof(int) ? (object)Mathf.RoundToInt(a[i]) : (float)Mathf.RoundToInt(a[i]);
                case LiveKind.Bool: return a[i] >= 0.5f;
                case LiveKind.Enum: return type.IsEnum ? Enum.ToObject(type, Mathf.RoundToInt(a[i])) : (object)(float)Mathf.RoundToInt(a[i]);
                case LiveKind.Vector2: return new Vector2(a[i], a[i + 1]);
                case LiveKind.Vector3: return new Vector3(a[i], a[i + 1], a[i + 2]);
                case LiveKind.Vector4: return new Vector4(a[i], a[i + 1], a[i + 2], a[i + 3]);
                case LiveKind.Color: return new Color(a[i], a[i + 1], a[i + 2], a[i + 3]);
                default: return null;
            }
        }
    }

    /// <summary>One exposed value or trigger of the scene, at an OSCQuery-style address.</summary>
    public sealed class LiveParameter
    {
        public string path;
        public object target;          // the component (or its Transform)
        public UnityEngine.Object unityTarget;
        public LiveAccessor accessor;
        public int index;              // in LiveTree.Parameters
        public int offset = -1;        // in the numeric arrays, numeric kinds only
        public string componentName;   // short type name of the component, "Transform" for the transform

        // Rich values (String, Gradient, Curve): last value seen, to detect changes
        internal object sentObject;
        internal string sentJson;

        public LiveKind Kind => accessor.kind;
        public int Dims => accessor.dims;
        public bool IsAlive => unityTarget != null;
    }
}
