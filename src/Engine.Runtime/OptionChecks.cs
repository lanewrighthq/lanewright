using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Runtime;

/// <summary>
/// The checks of the runtime's options, in one style: each options class has a <c>Validated()</c> that throws on the
/// first value out of range. Its constructor-side users call it, and <see cref="AddValidatedOptions{T}"/> runs it when
/// the host starts, so that a bad value stops the host instead of its first request.
/// </summary>
public static class OptionChecks
{
    // The longest wait Task.Delay takes.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>Whether a wait of this length can be waited.</summary>
    public static bool IsDelay(TimeSpan value) => value > TimeSpan.Zero && value <= MaxDelay;

    /// <summary>Registers the options, checked by <paramref name="validate"/> when they are built and when the host starts.</summary>
    public static IServiceCollection AddValidatedOptions<T>(this IServiceCollection services, Action<T> validate)
        where T : class
    {
        services.AddSingleton<IValidateOptions<T>>(new Validator<T>(validate));
        services.AddOptions<T>().ValidateOnStart();
        return services;
    }

    /// <exception cref="ArgumentException">The condition does not hold.</exception>
    /// <param name="valid">Whether the option is in range.</param>
    /// <param name="owner">What the options are of, such as <c>job executor</c>.</param>
    /// <param name="problem">The rule the option breaks, naming it.</param>
    public static void Require(bool valid, string owner, string problem)
    {
        if (!valid)
        {
            throw new ArgumentException($"Invalid {owner} options: {problem}");
        }
    }

    private sealed class Validator<T>(Action<T> validate) : IValidateOptions<T>
        where T : class
    {
        public ValidateOptionsResult Validate(string? name, T options)
        {
            try
            {
                validate(options);
                return ValidateOptionsResult.Success;
            }
            catch (ArgumentException invalid)
            {
                return ValidateOptionsResult.Fail(invalid.Message);
            }
        }
    }
}
