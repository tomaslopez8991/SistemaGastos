using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SistemaGastos.Application.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace SistemaGastos.Infraestructure.Services
{
    public class DolarService : IDolarService
    {
        private readonly IMemoryCache _cache;
        private readonly HttpClient _httpClient;
        private const string CacheKey = "DolarBolsa";
        private const int CacheDurationInHours = 24;
        private readonly string _dolarApiUrl;

        public DolarService(IMemoryCache cache, HttpClient httpClient, IConfiguration configuration)
        {
            _cache = cache;
            _httpClient = httpClient;
            _dolarApiUrl = configuration["DolarApi:BolsaUrl"];
        }

        public async Task<decimal> GetDolarTarjetaAsync()
        {
            if (!_cache.TryGetValue(CacheKey, out decimal dolarTarjeta))
            {
                dolarTarjeta = await ObtenerValorDolarTarjetaAsync();

                // Guardar en caché por 24 horas
                var cacheEntryOptions = new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(CacheDurationInHours)
                };

                _cache.Set(CacheKey, dolarTarjeta, cacheEntryOptions);
            }
            return dolarTarjeta;
        }

        public async Task<decimal> GetDolarBolsaAsync()
        {
            if (!_cache.TryGetValue(CacheKey, out decimal dolarBolsa))
            {
                dolarBolsa = await ObtenerValorDolarBolsaAsync();

                // Guardar en caché por 24 horas
                var cacheEntryOptions = new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(CacheDurationInHours)
                };

                _cache.Set(CacheKey, dolarBolsa, cacheEntryOptions);
            }
            return dolarBolsa;
        }

        public async Task<decimal> GetDolarBolsaOnDateAsync(DateTime date)
        {
            if (date.Date > DateTime.Today)
                throw new ArgumentException("La cotización histórica no puede ser futura.");
            var key = $"DolarBolsa:{date:yyyy-MM-dd}";
            if (_cache.TryGetValue(key, out decimal cached)) return cached;
            // Fines de semana/feriados: última cotización publicada, nunca una posterior.
            for (var offset = 0; offset <= 7; offset++)
            {
                var candidate = date.Date.AddDays(-offset);
                using var response = await _httpClient.GetAsync(
                    $"https://api.argentinadatos.com/v1/cotizaciones/dolares/bolsa/{candidate:yyyy/MM/dd}");
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound) continue;
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                if (!root.TryGetProperty("venta", out var sale) || !sale.TryGetDecimal(out var rate) || rate <= 0
                    || !root.TryGetProperty("fecha", out var published)
                    || !DateTime.TryParse(published.GetString(), out var publishedDate)
                    || publishedDate.Date > date.Date || publishedDate.Date < date.Date.AddDays(-7)) continue;
                _cache.Set(key, rate, TimeSpan.FromDays(30));
                return rate;
            }
            throw new InvalidOperationException($"No se encontró cotización MEP para el vencimiento {date:dd/MM/yyyy}. No se pesificó el saldo.");
        }

        private async Task<decimal> ObtenerValorDolarBolsaAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync(_dolarApiUrl);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                decimal valorDolarTarjeta = root.GetProperty("venta").GetDecimal();
                return valorDolarTarjeta;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error al obtener el valor del dólar bolsa: {ex.Message}");
                return 0m;
            }
        }

        private async Task<decimal> ObtenerValorDolarTarjetaAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync(_dolarApiUrl);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                decimal valorDolarTarjeta = root.GetProperty("venta").GetDecimal();
                return valorDolarTarjeta;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error al obtener el valor del dólar tarjeta: {ex.Message}");
                return 0m;
            }
        }
    }
}
