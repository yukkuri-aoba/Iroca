// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// 2 つの側のどちらへ付けるか決まっていない節を、切り離すつながりの合計が最も小さくなるように分ける(最小カット。Dinic の方法で流せるだけ流して求める)。
    /// 節の番号は 1〜(節の数)。分け方が 1 通りでないときは、始めの側がいちばん狭くなる分け方になる(流す順に依らない)。
    /// </summary>
    internal sealed unsafe class BorderCut {
        // つながりの重みの上限。流し切ると、逆向きに流せる量は両向きの重みの和になるので、その和が int に収まる大きさ。
        private const int WeightMax = int.MaxValue / 2;

        // 節 0 = 始めの側、最後の節 = 終わりの側。辺は、向きの逆な 2 本を続けて置く(e ^ 1 が逆向き)。どの表も scratch から借りる。
        private readonly int _end, _capacity;
        private readonly int* _firstEdge, _level, _at, _queue, _path;
        private readonly int* _to, _nextEdge, _room;
        private int _edges, _reached;       // _reached = 前の段分けで届いた節の数(_queue の先頭から)

        /// <summary>links = <see cref="Link"/>・<see cref="LinkStart"/>・<see cref="LinkEnd"/> を呼ぶ回数の上限。scratch は、使い終わるまで返さないこと。</summary>
        public BorderCut(int nodes, int links, WorkScratch scratch) {
            _end = nodes + 1;
            _capacity = checked(2 * links);
            _firstEdge = scratch.Int(_end + 1, clear: false);
            new Span<int>(_firstEdge, _end + 1).Fill(-1);
            _level = scratch.Int(_end + 1, clear: true);
            _at = scratch.Int(_end + 1, clear: false);
            _queue = scratch.Int(_end + 1, clear: false);
            _path = scratch.Int(_end + 1, clear: false);
            _to = scratch.Int(Math.Max(1, _capacity), clear: false);
            _nextEdge = scratch.Int(Math.Max(1, _capacity), clear: false);
            _room = scratch.Int(Math.Max(1, _capacity), clear: false);
        }

        /// <summary>始めの側と節のつながり。</summary>
        public void LinkStart(int node, long weight) => Add(0, node, weight, 0);

        /// <summary>終わりの側と節のつながり。</summary>
        public void LinkEnd(int node, long weight) => Add(node, _end, weight, 0);

        /// <summary>節どうしのつながり。</summary>
        public void Link(int a, int b, long weight) => Add(a, b, weight, weight);

        /// <summary>分ける。1 度だけ呼ぶ。</summary>
        public void Solve() {
            while (Layer()) {
                int length = 0;     // 始めの側から v までの道の長さ
                for (int v = 0; ;) {
                    if (v == _end) {
                        v = Pour(ref length);
                        continue;
                    }
                    int e = _at[v];
                    while (e >= 0 && !(_room[e] > 0 && _level[_to[e]] == _level[v] + 1)) {
                        e = _nextEdge[e];
                    }
                    _at[v] = e;
                    if (e >= 0) {
                        _path[length++] = e;
                        v = _to[e];
                    } else if (length == 0) {
                        break;
                    } else {
                        // 行き止まり。1 つ戻って、その辺は使わない。
                        v = _to[_path[--length] ^ 1];
                        _at[v] = _nextEdge[_at[v]];
                    }
                }
            }
        }

        /// <summary><see cref="Solve"/> の後、節が始めの側か(最後の段分けで、始めの側からまだ流せる節)。</summary>
        public bool IsStartSide(int node) => _level[node] > 0;

        private void Add(int a, int b, long forward, long back) {
            if (_edges + 2 > _capacity) {
                throw new InvalidOperationException($"links more than {_capacity / 2}");
            }
            AddOne(a, b, forward);
            AddOne(b, a, back);
        }

        private void AddOne(int from, int to, long room) {
            _to[_edges] = to;
            _room[_edges] = (int)Math.Min(room, WeightMax);
            _nextEdge[_edges] = _firstEdge[from];
            _firstEdge[from] = _edges++;
        }

        // まだ流せる辺だけを通った、始めの側からの段数を付ける(0 = 届かない)。戻り値は、終わりの側に届いたか。前の段分けで届いた節だけを元に戻す(遠くの節には触らない)。
        private bool Layer() {
            for (int i = 0; i < _reached; i++) {
                _level[_queue[i]] = 0;
            }
            int head = 0, tail = 0;
            Reach(0, 1);
            while (head < tail && _level[_end] == 0) {
                int v = _queue[head++];
                for (int e = _firstEdge[v]; e >= 0; e = _nextEdge[e]) {
                    if (_room[e] > 0 && _level[_to[e]] == 0) {
                        Reach(_to[e], _level[v] + 1);
                    }
                }
            }
            _reached = tail;
            return _level[_end] > 0;

            void Reach(int v, int level) {
                _level[v] = level;
                _at[v] = _firstEdge[v];
                _queue[tail++] = v;
            }
        }

        // 道 _path に、流せるだけ流す。いっぱいになった最初の辺から先を道から外し、その手前の節を返す。
        private int Pour(ref int length) {
            int most = int.MaxValue, full = 0;
            for (int i = 0; i < length; i++) {
                most = Math.Min(most, _room[_path[i]]);
            }
            for (int i = length - 1; i >= 0; i--) {
                int e = _path[i];
                _room[e] -= most;
                _room[e ^ 1] += most;
                full = _room[e] == 0 ? i : full;
            }
            length = full;
            return _to[_path[full] ^ 1];
        }
    }
}
