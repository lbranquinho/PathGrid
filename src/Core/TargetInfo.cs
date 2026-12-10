using System.Runtime.Versioning;

// Sem este atributo o .NET trata o programa como feito para uma versão antiga e liga o tratamento antigo de caminhos:
// System.IO e FileSystemWatcher recusam tudo acima de 260 caracteres. Fica no Core para valer nos quatro executáveis.
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
