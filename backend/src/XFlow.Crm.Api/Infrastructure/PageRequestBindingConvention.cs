using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Api.Infrastructure;

/// <summary>
/// Binds every <see cref="PageRequest"/> action parameter from top-level query keys
/// (<c>?page=2&amp;pageSize=50&amp;search=…</c>) whatever the parameter is called.
/// Without this, MVC uses the parameter name as a binding prefix when a key with that
/// name exists, so a parameter named <c>page</c> looked for <c>page.Page</c> and
/// silently fell back to page 1 / size 20.
/// </summary>
public sealed class PageRequestBindingConvention : IParameterModelConvention
{
    public void Apply(ParameterModel parameter)
    {
        if (parameter.ParameterType != typeof(PageRequest)) return;
        parameter.BindingInfo ??= new BindingInfo { BindingSource = BindingSource.Query };
        parameter.BindingInfo.BinderModelName = string.Empty;
    }
}
