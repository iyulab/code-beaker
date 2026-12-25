using CodeBeaker.Core.Interfaces;

namespace CodeBeaker.Core.Runtime;

/// <summary>
/// 개발환경에 따라 최적의 런타임을 선택하는 전략 클래스
/// </summary>
public sealed class RuntimeSelector
{
    private readonly Dictionary<string, List<IExecutionRuntime>> _runtimeMapping;
    private readonly RuntimePreference _defaultPreference;

    public RuntimeSelector(
        IEnumerable<IExecutionRuntime> availableRuntimes,
        RuntimePreference defaultPreference = RuntimePreference.Security)
    {
        _defaultPreference = defaultPreference;
        _runtimeMapping = new Dictionary<string, List<IExecutionRuntime>>(
            StringComparer.OrdinalIgnoreCase);

        // 런타임을 지원 환경별로 그룹화
        foreach (var runtime in availableRuntimes)
        {
            foreach (var env in runtime.SupportedEnvironments)
            {
                if (!_runtimeMapping.ContainsKey(env))
                {
                    _runtimeMapping[env] = new List<IExecutionRuntime>();
                }
                _runtimeMapping[env].Add(runtime);
            }
        }
    }

    /// <summary>
    /// 개발환경에 맞는 최적의 런타임 선택
    /// </summary>
    /// <param name="environment">개발환경 (python, nodejs, deno 등)</param>
    /// <param name="preference">선호 기준. 기본은 <see cref="RuntimePreference.Security"/></param>
    /// <param name="cancellationToken">취소 토큰</param>
    /// <returns>선택된 런타임, 없으면 null</returns>
    public async Task<IExecutionRuntime?> SelectBestRuntimeAsync(
        string environment,
        RuntimePreference? preference = null,
        CancellationToken cancellationToken = default)
    {
        preference ??= _defaultPreference;

        if (!_runtimeMapping.TryGetValue(environment, out var runtimes))
        {
            return null;
        }

        if (preference == RuntimePreference.Security)
        {
            // Never the next best: a caller who asked for isolation, or for nothing, must not find its
            // code on the host because the container daemon was down.
            var strongest = runtimes.Max(r => r.GetCapabilities().Isolation);
            runtimes = runtimes.Where(r => r.GetCapabilities().Isolation == strongest).ToList();
        }

        var availableRuntimes = new List<IExecutionRuntime>();
        foreach (var runtime in runtimes)
        {
            if (await runtime.IsAvailableAsync(cancellationToken))
            {
                availableRuntimes.Add(runtime);
            }
        }

        return preference.Value switch
        {
            RuntimePreference.Speed => availableRuntimes.MinBy(r => r.GetCapabilities().StartupTimeMs),
            RuntimePreference.Memory => availableRuntimes.MinBy(r => r.GetCapabilities().MemoryOverheadMB),
            _ => availableRuntimes.FirstOrDefault()
        };
    }

    /// <summary>
    /// 특정 런타임 타입 강제 선택
    /// </summary>
    public async Task<IExecutionRuntime?> SelectByTypeAsync(
        RuntimeType runtimeType,
        string environment,
        CancellationToken cancellationToken = default)
    {
        if (!_runtimeMapping.TryGetValue(environment, out var runtimes))
        {
            return null;
        }

        var runtime = runtimes.FirstOrDefault(r => r.Type == runtimeType);
        if (runtime == null)
        {
            return null;
        }

        return await runtime.IsAvailableAsync(cancellationToken) ? runtime : null;
    }

    /// <summary>
    /// 사용 가능한 모든 런타임 조회
    /// </summary>
    public async Task<List<IExecutionRuntime>> GetAvailableRuntimesAsync(
        string environment,
        CancellationToken cancellationToken = default)
    {
        if (!_runtimeMapping.TryGetValue(environment, out var runtimes))
        {
            return new List<IExecutionRuntime>();
        }

        var available = new List<IExecutionRuntime>();
        foreach (var runtime in runtimes)
        {
            if (await runtime.IsAvailableAsync(cancellationToken))
            {
                available.Add(runtime);
            }
        }

        return available;
    }
}

/// <summary>
/// 런타임 선택 기준
/// </summary>
public enum RuntimePreference
{
    /// <summary>
    /// 시작 속도 우선
    /// </summary>
    Speed,

    /// <summary>
    /// 가장 강하게 격리하는 런타임만 (기본값). 그것을 쓸 수 없으면 더 약한 것으로 내려가지 않고 고르지 않는다.
    /// </summary>
    Security,

    /// <summary>
    /// 메모리 사용량 최소화
    /// </summary>
    Memory
}
