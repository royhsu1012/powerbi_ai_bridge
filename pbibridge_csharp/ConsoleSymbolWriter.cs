namespace PBIBridgeCSharp {

    partial class Program {

        /// <summary>
        /// 繁中 Windows 的主控台預設是 cp950，裝不下 emoji —— 直接輸出會變成一排 "??"，看起來像亂碼。
        /// 包一層：常用的 emoji 換成文字標記，其他主控台編碼裝不下的字元直接拿掉。
        /// 主控台已經是 UTF-8 時不會用到這個類別，emoji 原樣輸出。
        /// </summary>
        sealed class ConsoleSymbolWriter : TextWriter {
            static readonly Dictionary<string, string> Tags = new() {
                ["🔐"] = "[安全]", ["💾"] = "[快照]", ["🛡"] = "[保護]", ["📋"] = "[稽核]",
                ["📂"] = "[實例]", ["🌐"] = "[網頁]", ["🔓"] = "[放行]",
                ["🎯"] = "[目標]", ["⚠"] = "[注意]", ["✅"] = "[OK]", ["❌"] = "[錯誤]", ["⛔"] = "[擋下]",
            };
            readonly TextWriter _inner;
            readonly System.Text.Encoding? _probe;   // 用來判斷「主控台裝不裝得下這個字」

            public ConsoleSymbolWriter(TextWriter inner, int codePage) {
                _inner = inner;
                try {
                    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                    _probe = System.Text.Encoding.GetEncoding(codePage,
                        System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
                } catch {
                    _probe = null;   // 拿不到碼頁就只做 emoji 對照，並拿掉代理字元組
                }
            }

            public override System.Text.Encoding Encoding => _inner.Encoding;

            string Clean(string? s) {
                if (string.IsNullOrEmpty(s)) return s ?? "";
                var sb = new System.Text.StringBuilder(s.Length);
                var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
                while (e.MoveNext()) {
                    var el = e.GetTextElement();
                    if (Tags.TryGetValue(el.Replace("️", ""), out var tag)) { sb.Append(tag); continue; }
                    if (_probe == null) {
                        if (!char.IsSurrogate(el[0])) sb.Append(el);
                        continue;
                    }
                    try { _probe.GetByteCount(el); sb.Append(el); }
                    catch (System.Text.EncoderFallbackException) { /* 主控台裝不下，拿掉 */ }
                }
                return sb.ToString();
            }

            public override void Write(char value)          => Write(value.ToString());
            public override void Write(string? value)       => _inner.Write(Clean(value));
            public override void WriteLine(string? value)   => _inner.WriteLine(Clean(value));
            public override void WriteLine()                => _inner.WriteLine();
            public override void Flush()                    => _inner.Flush();
        }

    }
}
