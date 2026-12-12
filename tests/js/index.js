'use strict';
// Entry point for `node --test tests/js/`: Node 22 resolves a directory argument as a module (this file), it does not
// scan it. Every *.test.js beside this file is loaded here, so the documented command runs them all. Equivalent:
// `node --test "tests/js/*.test.js"` (one process per file).
const fs = require('node:fs');
const path = require('node:path');

fs.readdirSync(__dirname)
    .filter((name) => name.endsWith('.test.js'))
    .sort()
    .forEach((name) => require(path.join(__dirname, name)));
