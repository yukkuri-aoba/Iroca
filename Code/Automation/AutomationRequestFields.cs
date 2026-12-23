// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Iroca {
    /// <summary>
    /// 依頼の JSON の欄の名前を、依頼の型(<see cref="SerializableAttribute"/> のクラス)の欄と突き合わせる。
    /// JsonUtility は知らない欄を何も知らせずに捨てるので、綴りの違う欄(autotune など)が既定の値のまま通ってしまう。
    /// 大文字小文字と '_' だけが違う欄は綴りの間違いとしてエラー、ほかの知らない欄は warnings にして処理を続ける。
    /// 既知の欄は型のフィールドから作る(型に欄を足せば、そのまま通る)。
    /// </summary>
    internal static class AutomationRequestFields {
        /// <summary>
        /// <paramref name="json"/> の欄を <paramref name="type"/> の欄と突き合わせる(配列・入れ子の依頼の型の中も)。
        /// 綴りの間違いがあればその文言、無ければ null。JSON として読めなければ何もしない(読めない依頼は JsonUtility の側で断る)。
        /// </summary>
        public static string Check(string json, Type type, List<string> warnings) {
            return UpdateCheck.MiniJson.Parse(json) is Dictionary<string, object> obj
                ? CheckObject(obj, type, "", warnings)
                : null;
        }

        /// <summary>
        /// 欄の名前 <paramref name="keys"/> を既知の欄 <paramref name="known"/> と比べる。<paramref name="path"/> は入れ子の場所
        /// ("changes[0]." など。上の段なら空)。
        /// </summary>
        public static string Compare(IEnumerable<string> keys, IList<string> known, string path, List<string> warnings) {
            foreach (string key in keys) {
                if (known.Contains(key)) {
                    continue;
                }
                string normalized = Normalize(key);
                string near = known.FirstOrDefault(k => Normalize(k) == normalized);
                if (near != null) {
                    return $"unknown field '{path}{key}': did you mean '{near}'?";
                }
                warnings.Add($"ignored the unknown field '{path}{key}' (known fields{(path.Length > 0 ? " there" : "")}: "
                    + string.Join(", ", known) + ").");
            }
            return null;
        }

        private static string CheckObject(Dictionary<string, object> obj, Type type, string path, List<string> warnings) {
            var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => !f.IsNotSerialized)
                .ToList();
            string error = Compare(obj.Keys, fields.Select(f => f.Name).ToList(), path, warnings);
            if (error != null) {
                return error;
            }
            foreach (var f in fields) {
                if (!obj.TryGetValue(f.Name, out object value)) {
                    continue;
                }
                var element = RequestElementType(f.FieldType);
                if (element == null) {
                    continue;
                }
                if (value is Dictionary<string, object> single) {
                    error = CheckObject(single, element, path + f.Name + ".", warnings);
                } else if (value is List<object> list) {
                    for (int i = 0; i < list.Count && error == null; i++) {
                        if (list[i] is Dictionary<string, object> entry) {
                            error = CheckObject(entry, element, $"{path}{f.Name}[{i}].", warnings);
                        }
                    }
                }
                if (error != null) {
                    return error;
                }
            }
            return null;
        }

        // 欄の型が依頼の型(またはその配列・List)なら、その型。数・文字列・その配列なら null。
        private static Type RequestElementType(Type t) {
            if (t.IsArray) {
                t = t.GetElementType();
            } else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) {
                t = t.GetGenericArguments()[0];
            }
            return t.IsClass && t != typeof(string) && t.IsSerializable ? t : null;
        }

        private static string Normalize(string name) => name.Replace("_", "").ToLowerInvariant();
    }
}
