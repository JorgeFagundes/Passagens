using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;

[assembly: AssemblyTitle("Passagens")]
[assembly: AssemblyProduct("Passagens")]
[assembly: AssemblyVersion("0.4.9.0")]
[assembly: AssemblyFileVersion("0.4.9.0")]

internal static class Inicio
{
    private static readonly Dictionary<string, Assembly> Componentes = new Dictionary<string, Assembly>(StringComparer.Ordinal);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string arquivo, IntPtr reservado, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool verificar = Array.IndexOf(args, "--verificar") >= 0;
        bool verificarSite = Array.IndexOf(args, "--verificar-site") >= 0;
        string pasta = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".dados");
        try
        {
            Directory.CreateDirectory(pasta);
            AppDomain.CurrentDomain.AssemblyResolve += BuscarComponente;
            PrepararComponente(pasta);
            return Rodar(pasta, verificar, verificarSite);
        }
        catch (Exception erro)
        {
            if (verificar || verificarSite)
            {
                File.WriteAllText(Path.Combine(pasta, "verificacao.txt"), "FALHA " + erro.GetType().Name + ": " + erro.Message);
            }
            else
            {
                MessageBox.Show(
                    "Não foi possível abrir o aplicativo. Confira se a pasta do executável permite gravação e se o WebView2 está instalado.",
                    "Passagens LATAM", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    // O carregador é preparado antes que o formulário do WebView2 seja resolvido.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Rodar(string pasta, bool verificar, bool verificarSite)
    {
        using (var janela = new TelaFlexivel(pasta, verificar, verificarSite))
        {
            Application.Run(janela);
            return janela.Saida;
        }
    }

    internal static Stream AbrirRecurso(string nome)
    {
        var recurso = Assembly.GetExecutingAssembly().GetManifestResourceStream(nome);
        if (recurso == null) throw new FileNotFoundException("Recurso ausente: " + nome);
        return recurso;
    }

    private static Assembly BuscarComponente(object sender, ResolveEventArgs args)
    {
        var nome = new AssemblyName(args.Name).Name;
        if (nome != "Microsoft.Web.WebView2.Core" && nome != "Microsoft.Web.WebView2.WinForms") return null;
        lock (Componentes)
        {
            Assembly componente;
            if (Componentes.TryGetValue(nome, out componente)) return componente;
            using (var origem = AbrirRecurso("SDK." + nome + ".dll"))
            using (var conteudo = new MemoryStream())
            {
                origem.CopyTo(conteudo);
                componente = Assembly.Load(conteudo.ToArray());
                Componentes.Add(nome, componente);
                return componente;
            }
        }
    }

    private static void PrepararComponente(string pasta)
    {
        using (var dll = AbrirRecurso("SDK.WebView2Loader.dll"))
        using (var conteudo = new MemoryStream())
        using (var sha = SHA256.Create())
        {
            dll.CopyTo(conteudo);
            byte[] dados = conteudo.ToArray();
            byte[] esperado = sha.ComputeHash(dados);
            string endereco = Path.Combine(pasta, "WebView2-" + BitConverter.ToString(esperado).Replace("-", ""));
            Directory.CreateDirectory(endereco);
            string arquivo = Path.Combine(endereco, "WebView2Loader.dll");
            if (!File.Exists(arquivo))
            {
                string temporario = Path.Combine(endereco, Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(temporario, dados);
                try { File.Move(temporario, arquivo); }
                catch (IOException) { if (!File.Exists(arquivo)) throw; }
                finally { if (File.Exists(temporario)) File.Delete(temporario); }
            }
            byte[] encontrado = sha.ComputeHash(File.ReadAllBytes(arquivo));
            if (BitConverter.ToString(encontrado) != BitConverter.ToString(esperado))
                throw new InvalidDataException("O componente local do WebView2 diverge da versão embutida.");
            // Carrega por caminho absoluto e restringe a busca das dependências do carregador.
            if (LoadLibraryEx(arquivo, IntPtr.Zero, 0x00000100 | 0x00001000) == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        string licenca = Path.Combine(pasta, "Licenca-WebView2.txt");
        if (!File.Exists(licenca))
            using (var origem = AbrirRecurso("SDK.Licenca.txt"))
            using (var destino = File.Create(licenca))
                origem.CopyTo(destino);
    }
}
