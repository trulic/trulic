#!/bin/bash

# Trulic Accumulating Parsers - Demo Script
# This script demonstrates the proof-of-concept implementation

set -e

echo "=========================================="
echo "Trulic Accumulating Parsers Demo"
echo "=========================================="
echo ""

# Navigate to proof-of-concept directory
cd "$(dirname "$0")/proof-of-concept"

echo "Building the proof-of-concept..."
dotnet build --verbosity quiet
echo "✓ Build successful"
echo ""

echo "Running test suite..."
echo ""
dotnet run
echo ""

echo "=========================================="
echo "Demo Complete!"
echo "=========================================="
echo ""
echo "See proof-of-concept/README.md for details"
echo ""
