using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;

internal sealed class ConsultaFlexivel
{
    private readonly AbaLatam site;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private readonly string leitor;
    internal const string InicioLatam = "https://www.latamairlines.com/br/pt";
    internal string EstadoCotacao { get; private set; }
    internal int Http { get { return site.Http; } }

    internal ConsultaFlexivel(AbaLatam site)
    {
        this.site = site;
        using (var arquivo = Inicio.AbrirRecurso("Passagens.latam.js"))
        using (var texto = new StreamReader(arquivo))
            leitor = texto.ReadToEnd().Replace("export function ", "function ");
    }

    internal async Task<Resultado> Buscar(Pesquisa pesquisa, bool milhas, CancellationToken cancelar)
    {
        cancelar.ThrowIfCancellationRequested();
        site.Navegar(pesquisa, milhas);
        return await Ler(pesquisa, milhas, false, cancelar);
    }

    internal async Task<ViagemCotada> CotarIdaEVolta(Pesquisa busca, bool milhas, CancellationToken cancelar)
    {
        EstadoCotacao = "voo-ida-nao-identificado";
        if (!busca.Volta.HasValue) throw new ArgumentException("A cotação precisa das duas datas.");
        var ida = await Buscar(busca, milhas, cancelar);
        if (ida.estado != "pronto") { EstadoCotacao = ida.estado == "tempo-esgotado" ? "tempo-esgotado-ida" : ida.estado; return null; }
        if (ida.trecho != "ida") return null;
        var escolhida = Melhor(ida, milhas);
        if (escolhida == null || !AbaLatam.EhListaDeOfertas(site.Navegador.Source)) return null;

        var codigo = "(() => {" + leitor +
            "\nconst l = lerOfertasNaAba(" + Argumentos(busca, milhas) + ");" +
            "if(l.estado !== 'pronto' || l.trecho !== 'ida') return null;" +
            "const alvo = " + json.Serialize(new { partida = escolhida.Partida, chegada = escolhida.Chegada,
                reais = escolhida.Reais, milhas = escolhida.Milhas }) + ";" +
            @"const cards = [...document.querySelectorAll('[data-testid^=wrapper-card-header-][role=button]')];
              const card = cards.find(e => {
                if (!e.getClientRects().length) return false;
                const texto = e.innerText.replace(/\s+/g, ' ');
                const valor = texto.match(/(?:BRL|R\$)\s*([\d.]+,\d{2})/i)?.[1];
                const pontos = texto.match(/([\d.]+)\s+milhas\b/i)?.[1];
                return texto.includes(alvo.partida.replace(/^0/, '') + ' ' + " + json.Serialize(busca.Origem) + @") &&
                  texto.includes(alvo.chegada.replace(/^0/, '')) &&
                  valor && Number(valor.replace(/\./g, '').replace(',', '.')) === alvo.reais &&
                  (pontos ? Number(pontos.replace(/\./g, '')) : 0) === alvo.milhas;
              });
              if (!card) return null;
              const id = card.getAttribute('data-testid').split('-').at(-1);
              if (!/^\d+$/.test(id)) return null;
              card.click();
              return id;
            })()";
        string item;
        try
        {
            item = json.Deserialize<string>(await site.Navegador.CoreWebView2.ExecuteScriptAsync(codigo));
        }
        catch (Exception) { return null; }
        if (item == null || !Regex.IsMatch(item, "^[0-9]{1,4}$")) return null;
        EstadoCotacao = "tarifa-ida-nao-abriu";
        var avancar = "(() => {" + leitor + "\n" +
            "const leitura = lerOfertasNaAba(" + Argumentos(busca, milhas) + ");" +
            "if (leitura.estado !== 'pronto' || leitura.trecho !== 'ida') return false;" +
            @"const tarifas = [...document.querySelectorAll('[data-testid^=bundle-detail-][data-testid$=-flight-select]')]
                .filter(e => !e.disabled && e.getAttribute('aria-disabled') !== 'true' && e.getClientRects().length &&
                  (e.tagName === 'BUTTON' || e.getAttribute('role') === 'button') &&
                  /escolher a tarifa (?:light|basic|econ[oô]mica|economy(?: light)?) e passa para o voo seguinte\b/iu
                    .test(e.innerText.replace(/\s+/g, ' ')));
              if (tarifas.length !== 1) return false;
              tarifas[0].click();
              return true;
            })()";
        bool avancou = false;
        try
        {
            for (int i = 0; i < 9 && !avancou; i++)
            {
                await Task.Delay(400, cancelar);
                if (!AbaLatam.EhListaDeOfertas(site.Navegador.Source)) return null;
                avancou = await site.Navegador.CoreWebView2.ExecuteScriptAsync(avancar) == "true";
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
        if (!avancou) return null;
        var volta = await Ler(busca, milhas, true, cancelar);
        EstadoCotacao = volta.estado == "tempo-esgotado" ? "tempo-esgotado-volta" : volta.estado;
        if (volta.estado != "pronto" || volta.trecho != "volta") return null;
        var confirmada = volta.idaSelecionada == null ? null : TarifaTrecho.DaOferta(volta.idaSelecionada, milhas);
        if (confirmada == null || confirmada.Partida != escolhida.Partida || confirmada.Chegada != escolhida.Chegada)
        {
            EstadoCotacao = "resumo-da-ida-divergente";
            return null;
        }
        var retorno = Melhor(volta, milhas);
        if (retorno == null) EstadoCotacao = "tarifa-volta-nao-identificada";
        return retorno == null ? null : new ViagemCotada {
            Pesquisa = busca, Milhas = milhas, Ida = confirmada, Volta = retorno
        };
    }

    internal static TarifaTrecho Melhor(Resultado resultado, bool milhas)
    {
        return resultado.estado == "pronto" && resultado.ofertas != null
            ? resultado.ofertas.Select(oferta => TarifaTrecho.DaOferta(oferta, milhas))
                .Where(t => t != null).OrderBy(t => t.Milhas).ThenBy(t => t.Reais).FirstOrDefault() : null;
    }

    private string Argumentos(Pesquisa pesquisa, bool milhas)
    {
        return json.Serialize(pesquisa.ParaLeitura()) + "," + json.Serialize(milhas ? "milhas" : "reais");
    }

    private async Task<Resultado> Ler(Pesquisa pesquisa, bool milhas, bool esperarVolta, CancellationToken cancelar)
    {
        var script = "(() => {" + leitor + "\n" +
            @"if (/tivemos um problema com os resultados|a busca está demorando mais que o normal/i.test(document.body.innerText))
                return {estado:'erro-site'};
              return lerOfertasNaAba(" + Argumentos(pesquisa, milhas) + ");})()";
        var atual = new Resultado { estado = "aguardando" };
        var ultimo = "tempo-esgotado";
        bool continuou = false;
        for (int i = 0; i < 13; i++)
        {
            cancelar.ThrowIfCancellationRequested();
            if (!site.Carregando && (site.Http == 401 || site.Http == 403 || site.Http == 429))
                return new Resultado { estado = "acesso" };
            if (!site.Carregando && site.Http >= 500)
                return new Resultado { estado = "servidor" };
            if (!site.Carregando && AbaLatam.EhLogin(site.Navegador.Source))
                return new Resultado { estado = "login" };
            if (!site.Carregando && AbaLatam.EhListaDeOfertas(site.Navegador.Source))
            {
                try
                {
                    string bruto = await site.Navegador.CoreWebView2.ExecuteScriptAsync(script);
                    atual = json.Deserialize<Resultado>(bruto) ?? atual;
                }
                catch (Exception) { atual = new Resultado { estado = "aguardando" }; }
                if (esperarVolta && !continuou && atual.estado == "pronto" && atual.trecho == "ida")
                {
                    var proximo = "(() => {" + leitor + "\n" +
                        "const resultado = lerOfertasNaAba(" + Argumentos(pesquisa, milhas) + ");" +
                        @"if (resultado.estado !== 'pronto' || resultado.trecho !== 'ida' ||
                              !/^[ \t]*Adicionado[ \t]*$/imu.test(document.body.innerText)) return false;
                          const btn = document.querySelector('button[data-testid=latam-plus-continue]');
                          if (!btn || btn.disabled || btn.getAttribute('aria-disabled') === 'true' ||
                              !btn.getClientRects().length || btn.getAttribute('aria-label') !==
                                  'Continuar e passar para o voo seguinte') return false;
                          btn.click();
                          return true;
                        })()";
                    try { continuou = await site.Navegador.CoreWebView2.ExecuteScriptAsync(proximo) == "true"; }
                    catch (Exception) { }
                }
                // Em uma navegação interna o URL e a lista anterior podem ficar
                // visíveis brevemente até que a LATAM aplique os novos filtros.
                if (atual.estado == "mudou" || atual.estado == "modo")
                    ultimo = atual.estado;
                else if (esperarVolta && atual.estado == "pronto" && atual.trecho == "volta" && atual.idaSelecionada == null)
                    ultimo = "resumo-da-ida-nao-identificado";
                else if (atual.estado != "aguardando" &&
                    (!esperarVolta || atual.estado != "pronto" || atual.trecho == "volta"))
                    return atual;
            }
            await Task.Delay(1100, cancelar);
        }
        return new Resultado { estado = ultimo };
    }
}
