using PathGrid.Core;
using System;
using System.Collections.Generic;

namespace PathGrid.Tests
{
    public static partial class Cases
    {
        public static void Path_KeepBothName_AddsCounter()
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a.txt", "a (2).txt" };
            T.Eq("a (3).txt", PathUtil.KeepBothName("a.txt", taken.Contains), "contador");
            T.Eq("pasta (2)", PathUtil.KeepBothName("pasta", n => n == "pasta"), "sem extensão");
            T.Eq(".gitignore (2)", PathUtil.KeepBothName(".gitignore", n => n == ".gitignore"), "só extensão");
        }

        public static void Path_Long_PrefixesDriveAndUnc()
        {
            T.Eq(@"\\?\C:\a\b", PathUtil.Long(@"C:\a\b"), "unidade");
            T.Eq(@"\\?\UNC\srv\share\x", PathUtil.Long(@"\\srv\share\x"), "rede");
            T.Eq(@"\\?\C:\a", PathUtil.Long(@"\\?\C:\a"), "já prefixado");
        }

        public static void Path_IsSameOrInside()
        {
            T.True(PathUtil.IsSameOrInside(@"C:\A\b", @"c:\a"), "dentro");
            T.True(PathUtil.IsSameOrInside(@"C:\a", @"C:\a"), "igual");
            T.True(!PathUtil.IsSameOrInside(@"C:\ab", @"C:\a"), "prefixo de nome não conta");
        }

        public static void Path_Parent_OfDriveRoot_IsEmpty()
        {
            T.Eq("", PathUtil.Parent(@"C:\"), "raiz");
            T.Eq(@"C:\", PathUtil.Parent(@"C:\a"), "primeiro nível");
            T.Eq(@"C:\a", PathUtil.Parent(@"C:\a\b\"), "barra final");
            T.Eq("", PathUtil.Parent(@"\\srv\share"), "raiz de rede");
            T.Eq(@"\\srv\share", PathUtil.Parent(@"\\srv\share\x"), "dentro da rede");
        }

        public static void Path_CombineNameSplitExt()
        {
            T.Eq(@"C:\a", PathUtil.Combine(@"C:\", "a"), "combina na raiz");
            T.Eq(@"C:\a\b", PathUtil.Combine(@"C:\a\", "b"), "combina com barra final");
            T.Eq("b.txt", PathUtil.Name(@"C:\a\b.txt"), "nome");
            string stem, ext;
            PathUtil.SplitExt("a.tar.gz", out stem, out ext);
            T.Eq("a.tar", stem, "radical"); T.Eq(".gz", ext, "extensão");
            PathUtil.SplitExt(".gitignore", out stem, out ext);
            T.Eq(".gitignore", stem, "radical oculto"); T.Eq("", ext, "sem extensão");
        }

        // O nome posto de lado nunca é o de um temporário de cópia, não é mais longo que ele, e o desfazer o reconhece.
        // O alvo cru de um atalho: só um caminho de letra, normalizado; o resto não é julgado seguro.
        public static void Path_LocalDrivePath_NormalizesOrRefuses()
        {
            T.Eq(@"C:\b.exe", PathUtil.LocalDrivePath(@"C:\a\..\b.exe"), "..");
            T.Eq(@"C:\x\y.exe", PathUtil.LocalDrivePath("C:/x/y.exe"), "barras");
            T.Eq(@"D:\p\q.ico", PathUtil.LocalDrivePath(@"D:\p\.\q.ico"), ".");
            T.Eq(null, PathUtil.LocalDrivePath(@"\\srv\share\a.exe"), "UNC");
            T.Eq(null, PathUtil.LocalDrivePath(@"\\?\C:\a.exe"), "prefixo longo");
            T.Eq(null, PathUtil.LocalDrivePath(@"rel\a.exe"), "relativo");
            T.Eq(null, PathUtil.LocalDrivePath(@"C:a.exe"), "relativo à pasta atual da unidade");
            T.Eq(null, PathUtil.LocalDrivePath(@"C:\a<b|.exe"), "caracteres inválidos");
            T.Eq(null, PathUtil.LocalDrivePath(""), "vazio");
            T.Eq(null, PathUtil.LocalDrivePath(null), "null");
            T.True(PathUtil.IsDriveLetterPath(@"E:\x\a.exe"), "letra");
            T.True(!PathUtil.IsDriveLetterPath(@"\\srv\s\a.exe"), "UNC não é letra");
            T.True(!PathUtil.IsDriveLetterPath(@"\\?\E:\a.exe"), "prefixo longo não é letra");
        }

        // OFFLINE, RECALL_ON_OPEN (0x40000) e RECALL_ON_DATA_ACCESS: só na nuvem; o resto não.
        public static void Path_CloudAttributes_AllThreeMarkCloudOnly()
        {
            foreach (uint a in new uint[] { 0x1000, 0x40000, 0x400000, 0x40000 | 0x10 })
                T.True((FsLocation.FlagsOf(a, 0) & ItemFlags.CloudOnly) != 0, "0x" + a.ToString("X"));
            T.True((FsLocation.FlagsOf(0x20 | 0x2, 0) & ItemFlags.CloudOnly) == 0, "ARCHIVE e HIDDEN não");
            T.Eq(0x3127u, AttrMask.Settable, "máscara do que se grava de volta");
        }

        public static void Path_AsideNames_NotTempAndRecognized()
        {
            string f = @"C:\d\a.txt";
            T.Eq(@"C:\d\a.txt.~pg.old", PathUtil.Aside(f, 1), "primeiro");
            T.Eq(@"C:\d\a.txt.~pg2.old", PathUtil.Aside(f, 2), "com número");
            T.True(Tuning.AsideSuffix.Length <= Tuning.TempSuffix.Length, "sufixo não mais longo que o do temporário");
            T.True(PathUtil.Aside(f, 1) != f + Tuning.TempSuffix, "não é o temporário");
            string shortTemp = PathUtil.ShortTemp(f), shortAside = PathUtil.ShortAside(f, 1);
            T.True(shortAside != shortTemp && shortAside.Length == shortTemp.Length, "curto: outro nome, mesmo tamanho");
            T.Eq(PathUtil.Parent(f), PathUtil.Parent(shortAside), "na mesma pasta");
            T.True(PathUtil.IsAsideOf(PathUtil.Aside(f, 1), f) && PathUtil.IsAsideOf(PathUtil.Aside(f, 12), f), "reconhece o comum");
            T.True(PathUtil.IsAsideOf(PathUtil.ShortAside(f, 3), f) && PathUtil.IsAsideOf(@"c:\D\A.TXT.~PG.OLD", f), "o curto, e sem caso");
            T.True(!PathUtil.IsAsideOf(f + Tuning.TempSuffix, f) && !PathUtil.IsAsideOf(shortTemp, f), "o temporário não");
            T.True(!PathUtil.IsAsideOf(@"C:\d\a.txt.~pgx.old", f) && !PathUtil.IsAsideOf(@"C:\d\b.txt.~pg.old", f)
                && !PathUtil.IsAsideOf(PathUtil.Aside(@"C:\e\a.txt", 1), f) && !PathUtil.IsAsideOf(f, f), "outros não");
        }

        public static void Path_NearestExisting_ClimbsToParentOrRoot()
        {
            var m = new MemLocation(); m.AddDir(@"X:\a");
            T.Eq(@"X:\a", PathUtil.NearestExisting(m, @"X:\a\b\c"), "sobe até existir");
            T.Eq("", PathUtil.NearestExisting(m, @"Y:\sumiu"), "unidade sumiu");
        }

        public static void Format_PtBr()
        {
            T.Eq("897 MB", Format.Size(897L * 1024 * 1024), "MB inteiro");
            T.Eq("2,1 MB", Format.Size(2202010), "uma casa abaixo de 10");
            T.Eq("1,6 GB", Format.Size(1717986918), "GB");
            T.Eq("0 B", Format.Size(0), "zero");
            T.Eq("34 MB/s", Format.Speed(34.2 * 1024 * 1024), "velocidade");
            T.Eq("~1h40", Format.Eta(6000), "horas"); T.Eq("~5 min", Format.Eta(290), "minutos"); T.Eq("~30 s", Format.Eta(30), "segundos");
            T.Eq("1.900", Format.Count(1900), "milhar");
        }

        public static void Pool_RentReturn_ReusesPageAlignedBlocks()
        {
            Block a = BlockPool.Rent();
            T.Eq(Tuning.Block, a.Capacity, "capacidade");
            T.True(a.Ptr != IntPtr.Zero && a.Ptr.ToInt64() % 4096 == 0, "alinhado em página");
            a.Count = 5;
            BlockPool.Return(a);
            Block b = BlockPool.Rent();
            T.True(object.ReferenceEquals(a, b), "reutiliza");
            T.Eq(0, b.Count, "Count zerado");
            BlockPool.Return(b);
        }
    }
}
