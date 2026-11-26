using System.Text.RegularExpressions;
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

    private static bool TelefoneBrasileiroValido(string telefone, out string telefoneLimpo)
    {
        telefoneLimpo = Regex.Replace(telefone ?? string.Empty, @"\D", "");

        if (telefoneLimpo.Length != 10 && telefoneLimpo.Length != 11)
            return false;

        if (new string(telefoneLimpo[0], telefoneLimpo.Length) == telefoneLimpo)
            return false;

        int ddd = int.Parse(telefoneLimpo.Substring(0, 2));
        if (ddd < 11 || ddd > 99)
            return false;

        if (telefoneLimpo.Length == 11 && telefoneLimpo[2] != '9')
            return false;

        string numeroSemDdd = telefoneLimpo.Substring(2);
        if (new string(numeroSemDdd[0], numeroSemDdd.Length) == numeroSemDdd)
            return false;

        return true;
    }

    public async Task<IActionResult> Index()
    {
        var hojeBrasilia = DateOnly.FromDateTime(ObterHoraBrasilia().Date);

        ViewBag.Servicos = await _context.Servicos.OrderBy(s => s.Nome).ToListAsync();

        ViewBag.Produtos = await _context.Produtos
            .Where(p => p.Quantidade > 0)
            .OrderBy(p => p.Nome)
            .ToListAsync();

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
    public async Task<IActionResult> ConfirmarAgendamentoComComprovante([FromBody] AgendamentoServicoRequest model)
    {
        if (model == null || string.IsNullOrWhiteSpace(model.NomeCliente) || model.NomeCliente.Trim().Length < 3)
            return Json(new { sucesso = false, message = "Informe seu nome completo." });

        if (!TelefoneBrasileiroValido(model.Telefone, out string telefoneLimpo))
            return Json(new { sucesso = false, message = "Informe um número de WhatsApp válido com DDD (ex: (16) 99999-8888)." });

        if (!model.ComprovanteEnviado)
            return Json(new { sucesso = false, message = "Envie o comprovante pelo WhatsApp antes de confirmar o agendamento." });

        if (!DateOnly.TryParse(model.Data, out DateOnly dataAgendamento) || !TimeOnly.TryParse(model.Hora, out TimeOnly horaAgendamento))
            return Json(new { sucesso = false, message = "Data ou horário inválido." });

        var agoraBrasilia = ObterHoraBrasilia();
        var hojeBrasilia = DateOnly.FromDateTime(agoraBrasilia.Date);

        if (dataAgendamento < hojeBrasilia)
            return Json(new { sucesso = false, message = "Não é possível agendar em datas passadas." });

        if (dataAgendamento == hojeBrasilia && horaAgendamento <= TimeOnly.FromDateTime(agoraBrasilia))
            return Json(new { sucesso = false, message = "Esse horário já passou. Escolha outro horário disponível." });

        var diaAberto = await _context.DiasAbertos.FirstOrDefaultAsync(d => d.Data == dataAgendamento);
        if (diaAberto == null)
            return Json(new { sucesso = false, message = "A agenda para essa data não está aberta." });

        bool bloqueado = await _context.Bloqueios.AnyAsync(b =>
            b.Data == dataAgendamento && (b.Hora == null || b.Hora == horaAgendamento));
        if (bloqueado)
            return Json(new { sucesso = false, message = "Esse horário ou dia foi bloqueado na agenda." });

        bool jaOcupado = await _context.Agendamentos.AnyAsync(a =>
            a.Data == dataAgendamento && a.Hora == horaAgendamento && a.Status != "falta");
        if (jaOcupado)
            return Json(new { sucesso = false, message = "Esse horário acabou de ser reservado por outro cliente. Escolha outro horário." });

        var servico = await _context.Servicos.FindAsync(model.ServicoId);
        if (servico == null)
            return Json(new { sucesso = false, message = "Selecione um serviço válido." });

        var novoAgendamento = new Agendamento
        {
            NomeCliente = model.NomeCliente.Trim(),
            Telefone = telefoneLimpo,
            ServicoNome = servico.Nome,
            PrecoServico = servico.Preco,
            Data = dataAgendamento,
            Hora = horaAgendamento,
            Status = "pendente"
        };

        _context.Agendamentos.Add(novoAgendamento);
        await _context.SaveChangesAsync();

        return Json(new { sucesso = true, message = "Agendamento registrado após envio do comprovante!" });
    }
}

public class AgendamentoServicoRequest
{
    public string NomeCliente { get; set; } = string.Empty;
    public string Telefone { get; set; } = string.Empty;
    public long ServicoId { get; set; }
    public string Data { get; set; } = string.Empty;
    public string Hora { get; set; } = string.Empty;
    public bool ComprovanteEnviado { get; set; }
}