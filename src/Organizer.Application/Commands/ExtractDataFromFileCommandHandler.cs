using MediatR;
using Microsoft.Extensions.Logging;
using Organizer.Application.Services;

namespace Organizer.Application.Commands;

public class ExtractDataFromFileCommandHandler : IRequestHandler<ExtractDataFromFileCommand, Guid>
{
    private readonly IFileDataExtractorService fileDataExtractorService;
    private readonly ILogger<ExtractDataFromFileCommandHandler> logger;
    private readonly IMediator mediator;

    public ExtractDataFromFileCommandHandler(IFileDataExtractorService fileDataExtractorService,
        ILogger<ExtractDataFromFileCommandHandler> logger, IMediator mediator)
    {
        this.fileDataExtractorService = fileDataExtractorService;
        this.logger = logger;
        this.mediator = mediator;
    }

    public async Task<Guid> Handle(ExtractDataFromFileCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var file = await fileDataExtractorService.ExtractFileDataAsync(request.FilePath, cancellationToken);
            return await mediator.Send(new CreateOrUpdateFileCommand { File = file }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index file {FilePath}, skipping", request.FilePath);
        }

        return Guid.Empty;
    }
}