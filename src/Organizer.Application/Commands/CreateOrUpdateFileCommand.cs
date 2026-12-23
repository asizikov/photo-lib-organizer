using MediatR;
using Organizer.Domain.Entities;

namespace Organizer.Application.Commands;

public class CreateOrUpdateFileCommand : IRequest<Guid>
{
    public required PhotoFile File { get; set; }
}