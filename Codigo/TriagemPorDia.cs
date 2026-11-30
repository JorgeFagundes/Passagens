using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal sealed class TriagemPorDia
{
    private const int TentativasPorDiaSemPreco = 2;

    private readonly List<ParDeDatas> pares;
    private readonly Dictionary<string, DiaTarifado> idas = new Dictionary<string, DiaTarifado>();
    private readonly Dictionary<string, DiaTarifado> voltas = new Dictionary<string, DiaTarifado>();
    private readonly HashSet<Pesquisa> amostrados = new HashSet<Pesquisa>();
    private readonly HashSet<Pesquisa> concluidos = new HashSet<Pesquisa>();
    private readonly Queue<ParDeDatas> agenda = new Queue<ParDeDatas>();

    internal TriagemPorDia(IEnumerable<Pesquisa> pesquisasOrdenadas)
    {
        pares = pesquisasOrdenadas.Select(p => new ParDeDatas {
            Pesquisa = p,
            Ida = ObterDia(idas, p, p.Ida),
            Volta = ObterDia(voltas, p, p.Volta.Value)
        }).ToList();
    }

    internal int DiasComPreco
    {
        get { return idas.Values.Count(d => d.Tarifa != null) + voltas.Values.Count(d => d.Tarifa != null); }
    }

    internal int TotalDias
    {
        get { return idas.Count + voltas.Count; }
    }

    internal Pesquisa ProximaAmostra()
    {
        if (agenda.Count == 0) PlanejarDatasNovas();
        var par = agenda.Count > 0 ? agenda.Dequeue() :
            pares.FirstOrDefault(p => !amostrados.Contains(p.Pesquisa) &&
                (PrecisaConsultar(p.Ida) || PrecisaConsultar(p.Volta)));
        if (par == null) return null;
        amostrados.Add(par.Pesquisa);
        if (par.Ida.Tarifa == null) par.Ida.Tentativas++;
        if (par.Volta.Tarifa == null) par.Volta.Tentativas++;
        return par.Pesquisa;
    }

    private void PlanejarDatasNovas()
    {
        // Um pareamento de cardinalidade máxima cobre o maior número de datas
        // com duas datas novas por consulta. A ordem de duração apenas desempata.
        var opcoes = pares.Where(p => !amostrados.Contains(p.Pesquisa) &&
                PrecisaConsultar(p.Ida) && PrecisaConsultar(p.Volta))
            .GroupBy(p => p.Ida).ToDictionary(g => g.Key, g => g.ToList());
        var escolhidos = new Dictionary<DiaTarifado, ParDeDatas>();
        foreach (var ida in opcoes.Keys.OrderBy(dia => opcoes[dia].Count))
            AlocarVolta(ida, opcoes, escolhidos, new HashSet<DiaTarifado>());

        var resultado = new HashSet<ParDeDatas>(escolhidos.Values);
        foreach (var par in pares.Where(p => resultado.Contains(p))) agenda.Enqueue(par);
    }

    private static bool AlocarVolta(DiaTarifado ida, Dictionary<DiaTarifado, List<ParDeDatas>> opcoes,
        Dictionary<DiaTarifado, ParDeDatas> escolhidos, HashSet<DiaTarifado> visitadas)
    {
        foreach (var par in opcoes[ida])
        {
            if (!visitadas.Add(par.Volta)) continue;
            ParDeDatas existente;
            if (!escolhidos.TryGetValue(par.Volta, out existente) ||
                AlocarVolta(existente.Ida, opcoes, escolhidos, visitadas))
            {
                escolhidos[par.Volta] = par;
                return true;
            }
        }
        return false;
    }

    internal void Registrar(Pesquisa par, ViagemCotada cotacao, bool concluida)
    {
        if (concluida) concluidos.Add(par);
        if (cotacao == null)
        {
            agenda.Clear();
            return;
        }
        Guardar(ObterDia(idas, par, par.Ida), cotacao.Ida);
        Guardar(ObterDia(voltas, par, par.Volta.Value), cotacao.Volta);
    }

    internal bool AindaFaltaPreco(Pesquisa par)
    {
        return QuantasDatasSemPreco(par) > 0;
    }

    internal int QuantasDatasSemPreco(Pesquisa par)
    {
        return (ObterDia(idas, par, par.Ida).Tarifa == null ? 1 : 0) +
            (ObterDia(voltas, par, par.Volta.Value).Tarifa == null ? 1 : 0);
    }

    internal IEnumerable<ViagemCotada> Combinar(bool milhas)
    {
        foreach (var item in pares)
        {
            if (concluidos.Contains(item.Pesquisa) || item.Ida.Tarifa == null || item.Volta.Tarifa == null) continue;
            var ida = item.Ida.Tarifa;
            var volta = item.Volta.Tarifa;
            TimeSpan chegada, partida;
            if (ida.DiasAteChegada < 0 || ida.DiasAteChegada > 7 ||
                !TimeSpan.TryParseExact(ida.Chegada, @"hh\:mm", CultureInfo.InvariantCulture, out chegada) ||
                !TimeSpan.TryParseExact(volta.Partida, @"hh\:mm", CultureInfo.InvariantCulture, out partida) ||
                item.Pesquisa.Ida.AddDays(ida.DiasAteChegada).Add(chegada) >= item.Pesquisa.Volta.Value.Add(partida))
                continue;
            yield return new ViagemCotada {
                Pesquisa = item.Pesquisa, Milhas = milhas, Ida = ida, Volta = volta, Estimada = true
            };
        }
    }

    private static bool PrecisaConsultar(DiaTarifado dia)
    {
        return dia.Tarifa == null && dia.Tentativas < TentativasPorDiaSemPreco;
    }

    private static DiaTarifado ObterDia(Dictionary<string, DiaTarifado> dias, Pesquisa p, DateTime data)
    {
        string chave = p.Origem + p.Destino + "|" + p.Adultos + "|" +
            data.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        DiaTarifado dia;
        if (!dias.TryGetValue(chave, out dia))
        {
            dia = new DiaTarifado();
            dias.Add(chave, dia);
        }
        return dia;
    }

    private static void Guardar(DiaTarifado dia, TarifaTrecho tarifa)
    {
        if (dia.Tarifa == null) dia.Tarifa = tarifa;
    }

    private sealed class DiaTarifado
    {
        internal TarifaTrecho Tarifa;
        internal int Tentativas;
    }

    private sealed class ParDeDatas
    {
        internal Pesquisa Pesquisa;
        internal DiaTarifado Ida;
        internal DiaTarifado Volta;
    }
}
