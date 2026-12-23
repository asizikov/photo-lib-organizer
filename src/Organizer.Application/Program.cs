using Organizer.Application;

// EXIF extraction and file timestamp operations still block worker threads.
ThreadPool.SetMinThreads(100, 100);

return await OrganizerCli.RunAsync(args);