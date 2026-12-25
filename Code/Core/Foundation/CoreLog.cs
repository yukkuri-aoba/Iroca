// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// Core から利用者に知らせたいことの差し込み口。Core はログを出さず、文も知らないので（docs/architecture.md の 2 章）、
    /// 上の層（Infra の IrocaLog）が起動時に差し込む。差し込まれていなければ（ハーネス）何もしない。
    /// </summary>
    internal static class CoreLog {
        /// <summary>保存してあるマスクを読めなかった。</summary>
        internal static Action<Exception> MaskDecodeFailed;
    }
}
