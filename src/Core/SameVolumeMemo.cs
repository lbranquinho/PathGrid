using System;
using System.Collections.Generic;

namespace PathGrid.Core
{
    // "Está no volume do destino?" para muitos itens de uma vez. No Windows a pergunta custa caro (GetVolumePathNameW
    // consulta cada pasta do caminho, uns 0,4 ms): com 20.000 itens isso eram segundos por consulta. O volume de um item
    // é o da pasta dele, a não ser que ele seja um link de pasta (volume montado ou junção): esse é perguntado por si.
    // Vale por uma consulta só; não é guardado entre trabalhos (volumes são montados e desmontados).
    public sealed class SameVolumeMemo
    {
        readonly ILocation _loc;
        readonly Dictionary<string, bool> _byFolder = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public SameVolumeMemo(ILocation loc)
        {
            if (loc == null) throw new ArgumentNullException("loc");
            _loc = loc;
        }

        public bool Same(string path, string dest)
        {
            string parent = PathUtil.Parent(path ?? "");
            if (parent == "") return _loc.SameVolume(path, dest);
            Item it;
            try { it = _loc.Stat(path); }
            catch (Exception) { return _loc.SameVolume(path, dest); }
            if (it != null && (it.Flags & ItemFlags.DirLink) != 0) return _loc.SameVolume(path, dest);
            string key = parent + "|" + dest;
            bool same;
            if (!_byFolder.TryGetValue(key, out same))
            {
                same = _loc.SameVolume(parent, dest);
                _byFolder[key] = same;
            }
            return same;
        }
    }
}
