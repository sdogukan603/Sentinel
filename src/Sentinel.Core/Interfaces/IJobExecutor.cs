
using Sentinel.Core.Entities;

namespace Sentinel.Core.Interfaces;

public interface IJobExecutor
{
    Task ExecuteAsync(
        Job job,
        CancellationToken cancellationToken);
}
