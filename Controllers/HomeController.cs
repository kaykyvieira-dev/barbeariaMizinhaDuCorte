using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MizinhaDuCorte.Data;
using MizinhaDuCorte.Models;

namespace MizinhaDuCorte.Controllers;

public class HomeController : Controller
{
    private readonly ApplicationDbContext _context;

    public HomeController(ApplicationDbContext context)
    {
        _context = context;
    }

    private DateTime ObterHoraBrasilia()
    {
        try
        {
            var fuso = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, fuso);
        }
        catch
        {
            return DateTime.UtcNow.AddHours(-3);
        }
    }

    public async Task<IActionResult> Index()
    {
        var hojeBrasilia = DateOnly.FromDateTime(ObterHoraBrasilia().Date);

        ViewBag.Servicos = await _context.Servicos.OrderBy(s => s.Nome).ToListAsync();

        ViewBag.Produtos = await _context.Produtos
            .Where(p => p.Quantidade > 0)
            .OrderBy(p => p.Nome)
            .ToListAsync();

        // Filtra apenas datas de hoje em diante
        ViewBag.DiasAbertos = await _context.DiasAbertos
            .Where(d => d.Data >= hojeBrasilia)
            .OrderBy(d => d.Data)
            .ToListAsync();

        return View();
    }

    [HttpGet]
    public async Task<JsonResult> ObterHorariosDisponiveis(string data)
    {
        if (!DateOnly.TryParse(data, out DateOnly dataSelecionada))
            return Json(new { erro = "Data inválida." });

        var agoraBrasilia = ObterHoraBrasilia();
        var hojeBrasilia = DateOnly.FromDateTime(agoraBrasilia.Date);

        if (dataSelecionada < hojeBrasilia)
            return Json(new List<string>());

        var diaAberto = await _context.DiasAbertos.FirstOrDefaultAsync(d => d.Data == dataSelecionada);
        if (diaAberto == null)
            return Json(new List<string>());

        var bloqueioTotal = await _context.Bloqueios.AnyAsync(b => b.Data == dataSelecionada && b.Hora == null);
        if (bloqueioTotal)
            return Json(new List<string>());

        var agendamentosExistentes = await _context.Agendamentos
            .Where(a => a.Data == dataSelecionada && a.Status != "falta")
            .Select(a => a.Hora.ToString())
            .ToListAsync();

        var bloqueiosHorarios = await _context.Bloqueios
            .Where(b => b.Data == dataSelecionada && b.Hora != null)
            .Select(b => b.Hora!.Value.ToString())
            .ToListAsync();

        var indisponiveis = agendamentosExistentes
            .Select(h => h.Substring(0, 5))
            .Concat(bloqueiosHorarios.Select(h => h.Substring(0, 5)))
            .ToHashSet();

        var horariosDisponiveis = new List<string>();
        TimeOnly inicio = diaAberto.HoraInicio;
        TimeOnly fim = diaAberto.HoraFim;
        TimeOnly horaAtual = TimeOnly.FromDateTime(agoraBrasilia);

        while (inicio <= fim)
        {
            string slot = inicio.ToString("HH:mm");
            bool horarioPassouHoje = (dataSelecionada == hojeBrasilia && inicio <= horaAtual);

            if (!indisponiveis.Contains(slot) && !horarioPassouHoje)
            {
                horariosDisponiveis.Add(slot);
            }
            inicio = inicio.AddMinutes(15);
        }

        return Json(horariosDisponiveis);
    }

    [HttpPost]
    public async Task<IActionResult> CriarAgendamento([FromBody] AgendamentoRequest model)
    {
        if (model == null)
            return Json(new { sucesso = false, message = "Dados inválidos." });

        if (!model.ServicoId.HasValue && !model.ProdutoId.HasValue)
            return Json(new { sucesso = false, message = "Escolha pelo menos um serviço ou produto." });

        var novoAgendamento = new Agendamento
        {
            NomeCliente = model.NomeCliente,
            Telefone = model.Telefone,
            Data = DateOnly.Parse(model.Data),
            Hora = TimeOnly.Parse(model.Hora),
            Status = "pendente"
        };

        if (model.ServicoId.HasValue)
        {
            var servico = await _context.Servicos.FindAsync(model.ServicoId.Value);
            if (servico != null)
            {
                novoAgendamento.ServicoNome = servico.Nome;
                novoAgendamento.PrecoServico = servico.Preco;
            }
        }
        else
        {
            novoAgendamento.ServicoNome = "Apenas Compra de Produto";
            novoAgendamento.PrecoServico = 0;
        }

        if (model.ProdutoId.HasValue)
        {
            var produto = await _context.Produtos.FindAsync(model.ProdutoId.Value);
            if (produto != null && produto.Quantidade > 0)
            {
                novoAgendamento.PrecoServico += produto.Preco;
                produto.Quantidade -= 1;
                _context.Produtos.Update(produto);
            }
            else
            {
                return Json(new { sucesso = false, message = "Produto esgotado ou inválido." });
            }
        }

        _context.Agendamentos.Add(novoAgendamento);
        await _context.SaveChangesAsync();

        return Json(new { sucesso = true, message = "Solicitação realizada com sucesso!" });
    }
}

public class AgendamentoRequest
{
    public string NomeCliente { get; set; } = string.Empty;
    public string Telefone { get; set; } = string.Empty;
    public long? ServicoId { get; set; }
    public string ServicoNome { get; set; } = string.Empty;
    public decimal PrecoServico { get; set; }
    public long? ProdutoId { get; set; }
    public string Data { get; set; } = string.Empty;
    public string Hora { get; set; } = string.Empty;
}