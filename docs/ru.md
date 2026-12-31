# TimeControl.Tasmota на русском

Библиотека для .NET 8 и 10 читает состояние реле Tasmota по локальному HTTP. Для сборки решения нужен SDK .NET 10. Для тестов обеих версий установите также среду .NET 8. [Сборка и установка](../README.md) · [Справочник API](api.md)

## Первое чтение

Используйте только своё тестовое устройство в доверенной сети. В `TASMOTA_ORIGIN` укажите адрес вида `http://<частный IPv4>`. При необходимости передайте пароль через защищённое хранилище. Запустите [консольный пример](../samples/Monitor/Program.cs) или [пример WPF](../samples/WpfMonitor/Program.cs). Оба примера только читают состояние.

```csharp
using TimeControl.Tasmota;

var origin = new Uri(Environment.GetEnvironmentVariable("TASMOTA_ORIGIN")!);
await using var client = new TasmotaClient(origin, options: new()
{
    Password = Environment.GetEnvironmentVariable("TASMOTA_PASSWORD")
});
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
try
{
    await foreach (var item in client.WatchAsync(1, TimeSpan.FromSeconds(5), stop.Token))
        Console.WriteLine($"{item.State} {item.Reason}");
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
```

При потере связи появляется `Unknown`. Опрос продолжится по прежнему адресу. Отсутствующие показатели энергии и Wi-Fi остаются пустыми. Если DHCP изменил адрес, создайте новый клиент после проверки адреса и сохраните исходную привязку.

## Безопасное управление

Для `SetAsync` нужен полный MAC, проверенный при первоначальной настройке. Используйте один клиент на устройство. Библиотека сверяет MAC и канал перед запросом. `Unchanged` означает, что реле уже в нужном состоянии. `Confirmed` означает, что прошивка подтвердила команду. При `Indeterminate` действие могло выполниться. Прочитайте состояние заново и решите, что делать дальше. Автоматический повтор может повторно запустить таймер устройства.

Поддерживается HTTP Basic. В обычной HTTP-сети пароль доступен наблюдателю. MAC не защищает от подмены. Проверки выполнялись на локальном имитаторе. [Ограничения](../SECURITY.md) · [Как сообщить об ошибке](../CONTRIBUTING.md)
