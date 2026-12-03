namespace AgentService.Api.Services;

internal static class AgentRetryPolicy
{
    internal const int MaxRetries = 2;

    internal static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        bool retryAllowed,
        CancellationToken cancellationToken,
        ILogger logger)
    {
        var retryCount = 0;

        while (true)
        {
            try
            {
                return await operation(cancellationToken);
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                retryAllowed &&
                retryCount < MaxRetries &&
                AgentErrorMapper.IsTransient(exception))
            {
                retryCount++;
                var delay = TimeSpan.FromMilliseconds(200 * (1 << (retryCount - 1)));

                logger.LogWarning(
                    "Agent transient failure for {OperationName}; category={FailureCategory}; retry={RetryNumber}/{MaxRetries}.",
                    operationName,
                    AgentErrorMapper.GetFailureCode(exception),
                    retryCount,
                    MaxRetries);

                await Task.Delay(delay, cancellationToken);
            }
        }
    }
}
