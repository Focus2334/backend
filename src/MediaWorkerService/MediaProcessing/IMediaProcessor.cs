using Contracts;

namespace MediaWorkerService.MediaProcessing;

/// <summary>
/// Выполнение ресурсоемкой работы по конвертации (ТЗ п.3 Сервис 3).
/// Возвращает URL результата (file:// URI локального файла либо имитация).
/// Бросает исключение при неудаче — консьюмер опубликует JobFailedEvent.
/// </summary>
public interface IMediaProcessor
{
    Task<string> ConvertAsync(ProcessMediaCommand command, CancellationToken cancellationToken);
}
