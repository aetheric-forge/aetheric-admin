using AethericForge.Runtime.Abstractions.Interfaces.Faculty.Services;
using AethericForge.Runtime.Institutions.Faculty;
using AethericForge.Runtime.Models.Institutions;

namespace AethericAdmin.Web.Hosting;

public interface IOperationsFaculty : IFaculty;

public sealed class OperationsFaculty(IFacultyContext context, IDean dean)
    : InstitutionBase(context), IOperationsFaculty
{
    public new IFacultyContext Context => (IFacultyContext)base.Context;
    public IDean Dean { get; } = dean ?? throw new ArgumentNullException(nameof(dean));
}

public interface IGovernanceFaculty : IFaculty;

public sealed class GovernanceFaculty(IFacultyContext context, IDean dean)
    : InstitutionBase(context), IGovernanceFaculty
{
    public new IFacultyContext Context => (IFacultyContext)base.Context;
    public IDean Dean { get; } = dean ?? throw new ArgumentNullException(nameof(dean));

}

public interface IFederationFaculty : IFaculty;

public sealed class FederationFaculty(IFacultyContext context, IDean dean)
    : InstitutionBase(context), IFederationFaculty
{
    public new IFacultyContext Context => (IFacultyContext)base.Context;
    public IDean Dean { get; } = dean ?? throw new ArgumentNullException(nameof(dean));
}
