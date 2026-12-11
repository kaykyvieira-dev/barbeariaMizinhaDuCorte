using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MizinhaDuCorte.Data;
using MizinhaDuCorte.Models;

namespace MizinhaDuCorte.Controllers;

[Authorize]
public class AdminController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly IConfiguration _configuration;

    public AdminController(ApplicationDbContext context, IConfiguration configuration)
    {
        _context = context;
        _configuration = configuration;
    }

    private void DefinirToast(string tipo, string mensagem)
    {
        TempData["ToastTipo"] = tipo;
        TempData["ToastMensagem"] = mensagem;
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

    public async Task<IActionResult> Index(
        string filtroFinanceiro = "mes",
        string filtroLista = "tudo",
        string statusFiltro = "",
        int? mes = null,
        int? ano = null)
    {
        DateTime agoraBrasilia = ObterHoraBrasilia();
        DateOnly hojeDateOnly = DateOnly.FromDateTime(agoraBrasilia.Date);

        var todosAgendamentos = await _context.Agendamentos
            .OrderByDescending(a => a.Data)
            .ThenByDescending(a => a.Hora)
            .ToListAsync();

        var concluidosFinanceiro = todosAgendamentos.Where(a => a.Status == "concluido");

        if (filtroFinanceiro == "hoje")
            concluidosFinanceiro = concluidosFinanceiro.Where(a => a.Data == hojeDateOnly);
        else if (filtroFinanceiro == "semana")
            concluidosFinanceiro = concluidosFinanceiro.Where(a => a.Data >= hojeDateOnly.AddDays(-7) && a.Data <= hojeDateOnly);
        else if (filtroFinanceiro == "mes")
            concluidosFinanceiro = concluidosFinanceiro.Where(a => a.Data.Month == hojeDateOnly.Month && a.Data.Year == hojeDateOnly.Year);
        else if (filtroFinanceiro == "ano")
            concluidosFinanceiro = concluidosFinanceiro.Where(a => a.Data.Year == hojeDateOnly.Year);

        ViewBag.Faturamento = concluidosFinanceiro.Sum(a => a.PrecoServico);
        ViewBag.TotalClientes = concluidosFinanceiro.Count();
        ViewBag.FiltroFinanceiro = filtroFinanceiro;

        IEnumerable<Agendamento> listaFiltrada = todosAgendamentos;

        if (filtroLista == "hoje")
            listaFiltrada = listaFiltrada.Where(a => a.Data == hojeDateOnly);
        else if (filtroLista == "semana")
            listaFiltrada = listaFiltrada.Where(a => a.Data >= hojeDateOnly.AddDays(-7) && a.Data <= hojeDateOnly);
        else if (filtroLista == "mes")
            listaFiltrada = listaFiltrada.Where(a => a.Data.Month == hojeDateOnly.Month && a.Data.Year == hojeDateOnly.Year);

        if (!string.IsNullOrEmpty(statusFiltro))
            listaFiltrada = listaFiltrada.Where(a => a.Status == statusFiltro);

        ViewBag.FiltroLista = filtroLista;
        ViewBag.StatusFiltro = statusFiltro;

        int anoAlvo = ano ?? hojeDateOnly.Year;
        int mesAlvo = mes ?? hojeDateOnly.Month;

        DateTime dtRef = new DateTime(anoAlvo, mesAlvo, 1);
        var culturePt = new CultureInfo("pt-BR");

        ViewBag.HojeBrasilia = hojeDateOnly;
        ViewBag.MesAtual = mesAlvo;
        ViewBag.AnoAtual = anoAlvo;
        ViewBag.NomeMes = dtRef.ToString("MMMM yyyy", culturePt);

        var dtAnterior = dtRef.AddMonths(-1);
        var dtProximo = dtRef.AddMonths(1);

        ViewBag.MesAnterior = dtAnterior.Month;
        ViewBag.AnoAnterior = dtAnterior.Year;
        ViewBag.MesProximo = dtProximo.Month;
        ViewBag.AnoProximo = dtProximo.Year;

        ViewBag.TodosAgendamentosCalendario = todosAgendamentos;
        ViewBag.Servicos = await _context.Servicos.OrderBy(s => s.Nome).ToListAsync();
        ViewBag.Produtos = await _context.Produtos.OrderBy(p => p.Nome).ToListAsync();
        ViewBag.DiasAbertos = await _context.DiasAbertos.OrderBy(d => d.Data).ToListAsync();
        ViewBag.Bloqueios = await _context.Bloqueios.OrderBy(b => b.Data).ThenBy(b => b.Hora).ToListAsync();

        return View(listaFiltrada.ToList());
    }

    [HttpGet]
    public async Task<IActionResult> VendaBalcao()
    {
        ViewBag.Produtos = await _context.Produtos
            .Where(p => p.Quantidade > 0)
            .OrderBy(p => p.Nome)
            .ToListAsync();

        return View();
    }

    [HttpPost]
    public async Task<IActionResult> RegistrarVendaBalcao(string nomeCliente, string telefone, long produtoId)
    {
        var produto = await _context.Produtos.FindAsync(produtoId);
        if (produto == null || produto.Quantidade <= 0)
        {
            TempData["Erro"] = "Produto indisponível ou esgotado.";
            return RedirectToAction(nameof(VendaBalcao));
        }

        var agoraBrasilia = ObterHoraBrasilia();

        var novaVenda = new Agendamento
        {
            NomeCliente = string.IsNullOrEmpty(nomeCliente) ? "Cliente Balcão" : nomeCliente,
            Telefone = string.IsNullOrEmpty(telefone) ? "Não informado" : telefone,
            ServicoNome = $"Produto: {produto.Nome}",
            PrecoServico = produto.Preco,
            Data = DateOnly.FromDateTime(agoraBrasilia.Date),
            Hora = TimeOnly.FromDateTime(agoraBrasilia),
            Status = "concluido"
        };

        produto.Quantidade -= 1;
        _context.Produtos.Update(produto);

        _context.Agendamentos.Add(novaVenda);
        await _context.SaveChangesAsync();

        DefinirToast("sucesso", $"Venda de '{produto.Nome}' registrada com sucesso!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> SalvarDiaAberto(DateOnly Data, TimeOnly HoraInicio, TimeOnly HoraFim, string tipoAbertura = "dia")
    {
        if (HoraFim <= HoraInicio)
        {
            DefinirToast("erro", "O horário de fechamento deve ser maior que o de abertura.");
            return RedirectToAction(nameof(Index));
        }

        int totalDias = tipoAbertura switch
        {
            "semana" => 7,
            "mes" => 30,
            _ => 1
        };

        var datasExistentes = await _context.DiasAbertos
            .Where(d => d.Data >= Data && d.Data < Data.AddDays(totalDias))
            .ToListAsync();

        for (int i = 0; i < totalDias; i++)
        {
            DateOnly dataAtual = Data.AddDays(i);
            var registroExistente = datasExistentes.FirstOrDefault(d => d.Data == dataAtual);

            if (registroExistente != null)
            {
                registroExistente.HoraInicio = HoraInicio;
                registroExistente.HoraFim = HoraFim;
                _context.DiasAbertos.Update(registroExistente);
            }
            else
            {
                _context.DiasAbertos.Add(new DiaAberto
                {
                    Data = dataAtual,
                    HoraInicio = HoraInicio,
                    HoraFim = HoraFim
                });
            }
        }

        await _context.SaveChangesAsync();
        DefinirToast("sucesso", totalDias == 1
            ? $"Agenda liberada para {Data:dd/MM/yyyy}!"
            : $"Agenda liberada por {totalDias} dias a partir de {Data:dd/MM/yyyy}!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> FecharDiaAberto(long id)
    {
        var dia = await _context.DiasAbertos.FindAsync(id);
        if (dia == null)
        {
            DefinirToast("erro", "Dia aberto não encontrado.");
            return RedirectToAction(nameof(Index));
        }

        string dataStr = dia.Data.ToString("dd/MM/yyyy");
        _context.DiasAbertos.Remove(dia);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", $"Dia {dataStr} fechado na agenda.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> SalvarBloqueio(Bloqueio bloqueio)
    {
        _context.Bloqueios.Add(bloqueio);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", bloqueio.Hora.HasValue
            ? $"Horário {bloqueio.Hora.Value:HH:mm} bloqueado em {bloqueio.Data:dd/MM/yyyy}."
            : $"Dia {bloqueio.Data:dd/MM/yyyy} bloqueado com sucesso.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> RemoverBloqueio(long id)
    {
        var bloqueio = await _context.Bloqueios.FindAsync(id);
        if (bloqueio == null)
        {
            DefinirToast("erro", "Bloqueio não encontrado.");
            return RedirectToAction(nameof(Index));
        }

        _context.Bloqueios.Remove(bloqueio);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", "Bloqueio removido com sucesso!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> AlterarStatus(long id, string novoStatus)
    {
        var agendamento = await _context.Agendamentos.FindAsync(id);
        if (agendamento == null)
        {
            DefinirToast("erro", "Agendamento não encontrado.");
            return RedirectToAction(nameof(Index));
        }

        agendamento.Status = novoStatus;
        await _context.SaveChangesAsync();

        string labelStatus = novoStatus == "concluido" ? "Concluído" : novoStatus == "falta" ? "Falta" : "Pendente";
        DefinirToast("sucesso", $"Status de {agendamento.NomeCliente} atualizado para {labelStatus}!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ExcluirAgendamento(long id)
    {
        var agendamento = await _context.Agendamentos.FindAsync(id);
        if (agendamento == null)
        {
            DefinirToast("erro", "Não foi possível excluir: agendamento não encontrado.");
            return RedirectToAction(nameof(Index));
        }

        string nomeCliente = agendamento.NomeCliente;
        _context.Agendamentos.Remove(agendamento);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", $"Agendamento de {nomeCliente} excluído.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> SalvarServico(Servico servico)
    {
        string precoStr = Request.Form["Preco"].ToString().Replace(',', '.');
        if (!decimal.TryParse(precoStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal precoConvertido) || precoConvertido <= 0)
        {
            DefinirToast("erro", "Informe um preço válido maior que zero para o serviço.");
            return RedirectToAction(nameof(Index));
        }

        servico.Preco = precoConvertido;
        servico.Tempo = string.IsNullOrWhiteSpace(servico.Tempo) ? "30 min" : servico.Tempo.Trim();

        bool ehNovo = servico.Id == 0;
        if (ehNovo)
            _context.Servicos.Add(servico);
        else
            _context.Servicos.Update(servico);

        await _context.SaveChangesAsync();
        DefinirToast("sucesso", ehNovo
            ? $"Serviço '{servico.Nome}' adicionado!"
            : $"Serviço '{servico.Nome}' atualizado!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ExcluirServico(long id)
    {
        var s = await _context.Servicos.FindAsync(id);
        if (s == null)
        {
            DefinirToast("erro", "Serviço não encontrado para exclusão.");
            return RedirectToAction(nameof(Index));
        }

        string nomeServico = s.Nome;
        _context.Servicos.Remove(s);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", $"Serviço '{nomeServico}' excluído.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> SalvarProduto(Produto produto)
    {
        string precoStr = Request.Form["Preco"].ToString().Replace(',', '.');
        if (!decimal.TryParse(precoStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal precoConvertido) || precoConvertido <= 0)
        {
            DefinirToast("erro", "Informe um preço válido maior que zero para o produto.");
            return RedirectToAction(nameof(Index));
        }

        if (produto.Quantidade < 0)
        {
            DefinirToast("erro", "A quantidade em estoque não pode ser negativa.");
            return RedirectToAction(nameof(Index));
        }

        produto.Preco = precoConvertido;

        bool ehNovo = produto.Id == 0;
        if (ehNovo)
            _context.Produtos.Add(produto);
        else
            _context.Produtos.Update(produto);

        await _context.SaveChangesAsync();
        DefinirToast("sucesso", ehNovo
            ? $"Produto '{produto.Nome}' adicionado ao estoque!"
            : $"Produto '{produto.Nome}' atualizado!");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ExcluirProduto(long id)
    {
        var p = await _context.Produtos.FindAsync(id);
        if (p == null)
        {
            DefinirToast("erro", "Produto não encontrado para exclusão.");
            return RedirectToAction(nameof(Index));
        }

        string nomeProduto = p.Nome;
        _context.Produtos.Remove(p);
        await _context.SaveChangesAsync();
        DefinirToast("sucesso", $"Produto '{nomeProduto}' excluído.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login()
    {
        if (User.Identity != null && User.Identity.IsAuthenticated)
            return RedirectToAction(nameof(Index));

        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Login(string usuario, string senha, bool lembrarMe = false)
    {
        string supabaseUrl = (_configuration["Supabase:Url"] ?? string.Empty).Trim().TrimEnd('/');
        string supabaseKey = (_configuration["Supabase:AnonKey"] ?? string.Empty).Trim();

        using var httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.Add("apikey", supabaseKey);

        var payload = new { email = usuario, password = senha };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var response = await httpClient.PostAsync($"{supabaseUrl}/auth/v1/token?grant_type=password", content);

        if (response.IsSuccessStatusCode)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Name, usuario),
                new Claim(ClaimTypes.Role, "Admin")
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            var authProperties = new AuthenticationProperties
            {
                IsPersistent = lembrarMe,
                ExpiresUtc = lembrarMe ? DateTimeOffset.UtcNow.AddDays(30) : null
            };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                authProperties);

            return RedirectToAction(nameof(Index));
        }

        ViewBag.Erro = "E-mail ou senha incorretos no Supabase Auth!";
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Index", "Home");
    }
}