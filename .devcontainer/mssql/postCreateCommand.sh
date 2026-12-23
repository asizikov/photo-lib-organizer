#!/bin/bash
dacpac="false"
sqlfiles="false"
SApassword=$1
dacpath=$2
sqlpath=$3
sqlcmd=(/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$SApassword" -C -d master -b)

sqlReady="false"
for i in {1..60};
do
    if "${sqlcmd[@]}" -Q "SELECT 1" > /dev/null
    then
        echo "SQL server ready"
        sqlReady="true"
        break
    else
        echo "Not ready yet..."
        sleep 1
    fi
done
if [ "$sqlReady" != "true" ]; then
    echo "SQL Server did not become ready" >&2
    exit 1
fi

for f in $dacpath/*
do
    if [ $f == $dacpath/*".dacpac" ]
    then
        dacpac="true"
        echo "Found dacpac $f"
    fi
done

for f in $sqlpath/*
do
    if [ $f == $sqlpath/*".sql" ]
    then
        sqlfiles="true"
        echo "Found SQL file $f"
    fi
done

if [ $sqlfiles == "true" ]
then
    for f in $sqlpath/*
    do
        if [ $f == $sqlpath/*".sql" ]
        then
            echo "Executing $f"
            "${sqlcmd[@]}" -i "$f" || exit 1
        fi
    done
fi

if [ $dacpac == "true" ] 
then
    for f in $dacpath/*
    do
        if [ $f == $dacpath/*".dacpac" ]
        then
            dbname=$(basename $f ".dacpac")
            echo "Deploying dacpac $f"
            /opt/sqlpackage/sqlpackage /Action:Publish /SourceFile:$f /TargetServerName:localhost /TargetDatabaseName:$dbname /TargetUser:sa /TargetPassword:$SApassword
        fi
    done
fi

dotnet tool install --global dotnet-ef
dotnet tool restore