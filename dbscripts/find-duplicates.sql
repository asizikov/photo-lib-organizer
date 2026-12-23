SELECT files.Hash, duplicates.CopyCount, files.FilePath
FROM PhotoFiles AS files
JOIN (
    SELECT Hash, COUNT(*) AS CopyCount
    FROM PhotoFiles
    WHERE Hash IS NOT NULL
    GROUP BY Hash
    HAVING COUNT(*) > 1
) AS duplicates ON duplicates.Hash = files.Hash
ORDER BY files.Hash, files.FilePath;
