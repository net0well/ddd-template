using System.Globalization;
using Application.Todos.Update;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Application.UnitTests.Validation;

public sealed class ValidationCultureTests
{
    [Fact]
    public void ValidationMessages_Should_BeInPortuguese_WhateverTheCurrentCulture()
    {
        // Arrange
        new ServiceCollection().AddApplication();
        CultureInfo original = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

        try
        {
            // Act
            ValidationResult result = new UpdateTodoCommandValidator()
                .Validate(new UpdateTodoCommand(Guid.CreateVersion7(), string.Empty));

            // Assert
            result.Errors.ShouldHaveSingleItem().ErrorMessage.ShouldContain("deve ser informad");
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
