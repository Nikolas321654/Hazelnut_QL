namespace HazelnutQL.Core.Validation;

public interface IValidationRule
{
    void Validate(ValidationContext context);
}
