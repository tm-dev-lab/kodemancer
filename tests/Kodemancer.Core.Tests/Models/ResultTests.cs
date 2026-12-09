using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Models;

public class ResultTests
{
    [Fact]
    public void Success_Value_IsReturned()
    {
        Result<int, ProviderError> r = 5;
        Assert.True(r.IsSuccess);
        Assert.Equal(5, r.Value);
    }

    [Fact]
    public void Failure_Value_Throws()
    {
        Result<int, ProviderError> r = new ProviderError.Timeout();
        Assert.False(r.IsSuccess);
        Assert.IsType<ProviderError.Timeout>(r.Error);
        Assert.Throws<InvalidOperationException>(() => r.Value);
    }

    [Fact]
    public void Success_Error_Throws()
    {
        Result<int, ProviderError> r = 1;
        Assert.Throws<InvalidOperationException>(() => r.Error);
    }

    [Fact]
    public void Match_Failure_CallsFailureBranch()
    {
        Result<int, ProviderError> r = new ProviderError.ConnectFailed();
        Assert.Equal("fail", r.Match(_ => "ok", _ => "fail"));
    }

    [Fact]
    public void Map_Success_TransformsValue()
    {
        Result<int, ProviderError> r = 2;
        Assert.Equal(4, r.Map(x => x * 2).Value);
    }

    [Fact]
    public void Map_Failure_KeepsError()
    {
        Result<int, ProviderError> r = new ProviderError.Timeout();
        Assert.IsType<ProviderError.Timeout>(r.Map(x => x * 2).Error);
    }

    [Fact]
    public void TryGetValue_Failure_ReturnsFalse()
    {
        Result<string, ProviderError> r = new ProviderError.Timeout();
        Assert.False(r.TryGetValue(out _));
    }

    [Fact]
    public void Default_Struct_IsNotSuccess()
    {
        Result<int, ProviderError> r = default;
        Assert.False(r.IsSuccess);
        Assert.Throws<InvalidOperationException>(() => r.Error);
    }

    [Fact]
    public void Ok_InterfaceValue_IsSuccess()
    {
        IReadOnlyList<int> entries = [1, 2, 3];
        Result<IReadOnlyList<int>, ProviderError> r = Result.Ok<IReadOnlyList<int>, ProviderError>(entries);
        Assert.True(r.IsSuccess);
        Assert.Same(entries, r.Value);
    }

    [Fact]
    public void Ok_InterfaceValueAsReturn_Compiles()
    {
        static Result<IReadOnlyList<int>, ProviderError> List() =>
            Result.Ok<IReadOnlyList<int>, ProviderError>([7]);
        Assert.Equal([7], List().Value);
    }

    [Fact]
    public void Fail_InterfaceValueType_IsFailure()
    {
        Result<IReadOnlyList<int>, ProviderError> r =
            Result.Fail<IReadOnlyList<int>, ProviderError>(new ProviderError.Timeout());
        Assert.False(r.IsSuccess);
        Assert.IsType<ProviderError.Timeout>(r.Error);
        Assert.Throws<InvalidOperationException>(() => r.Value);
    }

    [Fact]
    public void Fail_InterfaceError_IsFailure()
    {
        ITestError error = new TestError("boom");
        Result<int, ITestError> r = Result.Fail<int, ITestError>(error);
        Assert.False(r.IsSuccess);
        Assert.Same(error, r.Error);
    }

    [Fact]
    public void Fail_NullError_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Result.Fail<int, ProviderError>(null!));
    }

    [Fact]
    public void Ok_SameValueAsImplicit_IsEqual()
    {
        Result<int, ProviderError> implicitResult = 3;
        Assert.Equal(implicitResult, Result.Ok<int, ProviderError>(3));
    }

    public interface ITestError
    {
        string Code { get; }
    }

    private sealed record TestError(string Code) : ITestError;
}
