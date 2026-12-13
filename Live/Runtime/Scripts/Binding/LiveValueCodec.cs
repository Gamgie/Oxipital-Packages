using System;
using System.Collections.Generic;
using UnityEngine;

namespace Oxipital.Live
{
    /// <summary>
    /// JSON form of the values, the same in the protocol and in preset files:
    /// - 1-float kinds: a number (bool 0 / 1, enum its integer value)
    /// - Vector2/3/4, Color: an array of numbers (Color r, g, b, a, linear, HDR allowed)
    /// - String: a string
    /// - Gradient: {"mode": 0, "colors": [[t, r, g, b], ...], "alphas": [[t, a], ...]}
    /// - AnimationCurve: {"keys": [[time, value, inTangent, outTangent(, inWeight, outWeight, weightedMode)], ...], "pre": wrap,
    ///   "post": wrap}: the weights only on a weighted key, an infinite tangent (stepped key) as "Infinity" / "-Infinity"
    /// </summary>
    public static class LiveValueCodec
    {
        public static void WriteNumeric(LiveJsonWriter w, float[] values, int offset, int dims)
        {
            if (dims == 1) { w.Value(values[offset]); return; }
            w.BeginArray();
            for (int k = 0; k < dims; k++) w.Value(values[offset + k]);
            w.EndArray();
        }

        public static void WriteObject(LiveJsonWriter w, LiveKind kind, object value)
        {
            switch (kind)
            {
                case LiveKind.String:
                    w.Value(value as string ?? "");
                    break;
                case LiveKind.Gradient:
                    WriteGradient(w, value as Gradient);
                    break;
                case LiveKind.Curve:
                    WriteCurve(w, value as AnimationCurve);
                    break;
                default:
                    w.Null();
                    break;
            }
        }

        static void WriteGradient(LiveJsonWriter w, Gradient g)
        {
            if (g == null) { w.Null(); return; }
            w.BeginObject();
            w.Key("mode"); w.Value((int)g.mode);
            w.Key("colors");
            w.BeginArray();
            foreach (GradientColorKey k in g.colorKeys)
            {
                w.BeginArray(); w.Value(k.time); w.Value(k.color.r); w.Value(k.color.g); w.Value(k.color.b); w.EndArray();
            }
            w.EndArray();
            w.Key("alphas");
            w.BeginArray();
            foreach (GradientAlphaKey k in g.alphaKeys)
            {
                w.BeginArray(); w.Value(k.time); w.Value(k.alpha); w.EndArray();
            }
            w.EndArray();
            w.EndObject();
        }

        static void WriteCurve(LiveJsonWriter w, AnimationCurve c)
        {
            if (c == null) { w.Null(); return; }
            w.BeginObject();
            w.Key("keys");
            w.BeginArray();
            foreach (Keyframe k in c.keys)
            {
                w.BeginArray(); w.Value(k.time); w.Value(k.value); Tangent(w, k.inTangent); Tangent(w, k.outTangent);
                if (k.weightedMode != WeightedMode.None)
                {
                    w.Value(k.inWeight); w.Value(k.outWeight); w.Value((int)k.weightedMode);
                }
                w.EndArray();
            }
            w.EndArray();
            w.Key("pre"); w.Value((int)c.preWrapMode);
            w.Key("post"); w.Value((int)c.postWrapMode);
            w.EndObject();
        }

        /// <summary>A stepped key has an infinite tangent: JSON has no infinity, so it is the string "Infinity".</summary>
        static void Tangent(LiveJsonWriter w, float t)
        {
            if (float.IsPositiveInfinity(t)) w.Value("Infinity");
            else if (float.IsNegativeInfinity(t)) w.Value("-Infinity");
            else w.Value(t);
        }

        static float T(List<object> l, int i)
        {
            if (i >= l.Count) return 0;
            if (l[i] is double d) return (float)d;
            if (l[i] is string s) return s.StartsWith("-") ? float.NegativeInfinity : s.StartsWith("Inf") || s.StartsWith("inf") ? float.PositiveInfinity : 0;
            return 0;
        }

        /// <summary>Reads a parsed JSON value into floats. Missing components keep what values already holds.</summary>
        public static bool ReadNumeric(object json, float[] values, int offset, int dims)
        {
            switch (json)
            {
                case double d:
                    values[offset] = (float)d;
                    return true;
                case bool b:
                    values[offset] = b ? 1 : 0;
                    return true;
                case List<object> list:
                    int n = Math.Min(dims, list.Count);
                    for (int k = 0; k < n; k++)
                    {
                        if (list[k] is double dk) values[offset + k] = (float)dk;
                        else if (list[k] is bool bk) values[offset + k] = bk ? 1 : 0;
                    }
                    return n > 0;
                default:
                    return false;
            }
        }

        /// <summary>Builds the object value of a String, Gradient or Curve parameter from parsed JSON (null if invalid).</summary>
        public static object ReadObject(LiveKind kind, object json)
        {
            switch (kind)
            {
                case LiveKind.String:
                    return json as string ?? (json is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
                case LiveKind.Gradient:
                    return ReadGradient(json as Dictionary<string, object>);
                case LiveKind.Curve:
                    return ReadCurve(json as Dictionary<string, object>);
                default:
                    return null;
            }
        }

        static float F(List<object> l, int i, float fallback = 0) => i < l.Count && l[i] is double d ? (float)d : fallback;

        static Gradient ReadGradient(Dictionary<string, object> o)
        {
            if (o == null) return null;
            var g = new Gradient();
            var colors = new List<GradientColorKey>();
            var alphas = new List<GradientAlphaKey>();
            if (o.TryGetValue("colors", out object c) && c is List<object> cl)
                foreach (object k in cl)
                    if (k is List<object> kl) colors.Add(new GradientColorKey(new Color(F(kl, 1), F(kl, 2), F(kl, 3)), F(kl, 0)));
            if (o.TryGetValue("alphas", out object a) && a is List<object> al)
                foreach (object k in al)
                    if (k is List<object> kl) alphas.Add(new GradientAlphaKey(F(kl, 1, 1), F(kl, 0)));
            if (colors.Count == 0) colors.Add(new GradientColorKey(Color.white, 0));
            if (alphas.Count == 0) alphas.Add(new GradientAlphaKey(1, 0));
            g.SetKeys(colors.ToArray(), alphas.ToArray());
            g.mode = (GradientMode)(int)LiveJson.GetFloat(o, "mode", 0);
            return g;
        }

        static AnimationCurve ReadCurve(Dictionary<string, object> o)
        {
            if (o == null) return null;
            var keys = new List<Keyframe>();
            if (o.TryGetValue("keys", out object k) && k is List<object> kl)
                foreach (object key in kl)
                    if (key is List<object> l)
                    {
                        var kf = new Keyframe(F(l, 0), F(l, 1), T(l, 2), T(l, 3));
                        if (l.Count >= 7)
                        {
                            kf.inWeight = F(l, 4, 1 / 3f);
                            kf.outWeight = F(l, 5, 1 / 3f);
                            kf.weightedMode = (WeightedMode)(int)F(l, 6);
                        }
                        keys.Add(kf);
                    }
            var curve = new AnimationCurve(keys.ToArray());
            curve.preWrapMode = (WrapMode)(int)LiveJson.GetFloat(o, "pre", (float)WrapMode.ClampForever);
            curve.postWrapMode = (WrapMode)(int)LiveJson.GetFloat(o, "post", (float)WrapMode.ClampForever);
            return curve;
        }
    }
}
