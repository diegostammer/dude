<?php
/*
 * dude-tunnel.php - DUDE's HTTP tunnel script, protocol 1.
 *
 * DUDE ("DUDE Understands Database Engines", https://github.com/diegostammer/dude) can reach a database server that
 * only the web server can reach: DUDE posts the bytes of the database connection to this script, which passes them
 * on to the database server and back. The script carries raw TCP bytes, so every database DUDE supports works through
 * it. It does nothing else: it needs DUDE's token, connects only to the hosts and ports on its allow-list, and keeps
 * each connection's bytes in a private folder until DUDE has read them.
 *
 * Copyright (C) 2026 Diego Stammer and the DUDE contributors.
 *
 * This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
 * License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later
 * version. This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the
 * implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more
 * details: <https://www.gnu.org/licenses/>.
 *
 * Use: upload this file to a folder of the web server that runs PHP 7.4 or later (any name will do), and give DUDE its
 * address and the token below. Serve it over HTTPS. The web server may ask for a user name and password in front of
 * it (HTTP basic authentication); DUDE can send them.
 *
 * How it works: DUDE posts form fields. "t" is the token, "a" the action:
 *   check  h, p     answers whether h:p is allowed and can be reached (with the PHP version);
 *   open   id, h, p connects to h:p and relays for connection id until it closes (this request lasts as long);
 *   send   id, s, d queues the bytes d, number s of the connection, for the database server;
 *   recv   id, s    answers the bytes the database server sent, from number s on (waiting a while for some);
 *   close  id       closes the connection.
 * With e=1, d and the bytes answered are base64. Every answer starts with a line "DUDE <status>".
 */

// ---- Settings: DUDE fills them in when it saves the script. ----------------------------------------------------

// The token DUDE sends. Keep it secret; anyone who has it can use the allowed hosts through this script.
$DUDE_TOKEN = '__DUDE_TOKEN__';

// The database servers the script may connect to, as 'host:port' ('[address]:port' for an IPv6 address).
$DUDE_ALLOW = array(__DUDE_ALLOW__);

// The folder for the connections' bytes; empty uses the system's temporary folder.
$DUDE_SPOOL = '';

// ---- Limits. -----------------------------------------------------------------------------------------------------

define('DUDE_MAX_BYTES', 1048576);     // bytes in one send, or (about) in one answer to recv
define('DUDE_POLL_SECONDS', 20);       // how long recv waits for bytes
define('DUDE_IDLE_SECONDS', 90);       // a connection DUDE has not asked about for this long is closed
define('DUDE_CONNECT_SECONDS', 10);    // how long connecting to the database server may take
define('DUDE_MAX_CONNECTIONS', 64);    // connections open at once
define('DUDE_STALE_SECONDS', 600);     // left-over folders of connections older than this are removed

// ---- The script. -------------------------------------------------------------------------------------------------

@ini_set('zlib.output_compression', '0');
@ini_set('display_errors', '0');

function dude_reply($code, $status, $data = '')
{
    if (!headers_sent()) {
        http_response_code($code);
        header('Content-Type: application/octet-stream');
        header('Cache-Control: no-store');
        header('X-Content-Type-Options: nosniff');
    }

    $body = 'DUDE ' . $status . "\n" . $data;
    if (!headers_sent()) {
        header('Content-Length: ' . strlen($body));
    }

    echo $body;
    exit;
}

function dude_field($name)
{
    return isset($_POST[$name]) ? (string)$_POST[$name] : '';
}

function dude_number($name)
{
    $value = dude_field($name);
    if ($value === '' || !ctype_digit($value)) {
        dude_reply(400, 'error The request has no valid ' . $name . '.');
    }

    return (int)$value;
}

/** The allowed target "host:port" the request names; refuses the request otherwise. */
function dude_target()
{
    global $DUDE_ALLOW;
    $host = strtolower(trim(dude_field('h')));
    $port = dude_field('p');
    if ($host === '' || !ctype_digit($port) || (int)$port < 1 || (int)$port > 65535) {
        dude_reply(400, 'error The request names no host and port.');
    }

    $name = (strpos($host, ':') !== false ? '[' . trim($host, '[]') . ']' : $host) . ':' . (int)$port;
    foreach ($DUDE_ALLOW as $allowed) {
        if (strtolower(trim($allowed)) === $name) {
            return $name;
        }
    }

    dude_reply(403, 'error ' . $name . ' is not on the allow-list of the tunnel script.');
}

function dude_spool()
{
    global $DUDE_SPOOL, $DUDE_TOKEN;
    $base = $DUDE_SPOOL !== '' ? $DUDE_SPOOL : sys_get_temp_dir();
    $spool = rtrim($base, '/\\') . DIRECTORY_SEPARATOR . 'dude-tunnel-' . substr(hash('sha256', $DUDE_TOKEN), 0, 16);
    if (!is_dir($spool) && !@mkdir($spool, 0700) && !is_dir($spool)) {
        dude_reply(500, 'error The tunnel script cannot write to ' . $base . '.');
    }

    return $spool;
}

/** The folder of the request's connection, made when $create is set. */
function dude_connection($create)
{
    $id = dude_field('id');
    if (!preg_match('/^[0-9a-f]{32}$/', $id)) {
        dude_reply(400, 'error The request has no valid connection id.');
    }

    $spool = dude_spool();
    $dir = $spool . DIRECTORY_SEPARATOR . $id;
    if ($create && !is_dir($dir)) {
        $open = glob($spool . DIRECTORY_SEPARATOR . '*', GLOB_ONLYDIR);
        if (is_array($open) && count($open) >= DUDE_MAX_CONNECTIONS) {
            dude_reply(503, 'error Too many connections are open through the tunnel script.');
        }

        @mkdir($dir, 0700);
    }

    return $dir;
}

/** Writes a file whole: readers never see half of it. */
function dude_write($path, $data)
{
    $temporary = $path . '.' . getmypid() . '.tmp';
    file_put_contents($temporary, $data);
    rename($temporary, $path);
}

function dude_remove($dir)
{
    $names = @scandir($dir);
    if (is_array($names)) {
        foreach ($names as $name) {
            if ($name !== '.' && $name !== '..') {
                @unlink($dir . DIRECTORY_SEPARATOR . $name);
            }
        }
    }

    @rmdir($dir);
}

/** Removes the folders of connections nobody has used for a long time (a web server restart leaves them behind). */
function dude_sweep()
{
    $folders = glob(dude_spool() . DIRECTORY_SEPARATOR . '*', GLOB_ONLYDIR);
    foreach (is_array($folders) ? $folders : array() as $dir) {
        $used = @filemtime($dir . DIRECTORY_SEPARATOR . 'seen');
        if ($used === false) {
            $used = @filemtime($dir);
        }

        if ($used !== false && time() - $used > DUDE_STALE_SECONDS) {
            dude_remove($dir);
        }
    }
}

/** Writes all the bytes to the database server; false when it is gone. */
function dude_send_all($socket, $data)
{
    while ($data !== '') {
        $read = null;
        $write = array($socket);
        $except = null;
        if (@stream_select($read, $write, $except, DUDE_CONNECT_SECONDS) === false) {
            return false;
        }

        $written = @fwrite($socket, $data);
        if ($written === false || ($written === 0 && feof($socket))) {
            return false;
        }

        $data = (string)substr($data, $written);
    }

    return true;
}

function dude_check()
{
    $name = dude_target();
    $socket = @stream_socket_client('tcp://' . $name, $errno, $error, DUDE_CONNECT_SECONDS);
    if ($socket === false) {
        dude_reply(502, 'error The tunnel script cannot connect to ' . $name . ': ' . $error);
    }

    fclose($socket);
    dude_reply(200, 'ok ' . PHP_VERSION);
}

function dude_open()
{
    $name = dude_target();
    ignore_user_abort(true);
    @set_time_limit(0);
    dude_sweep();
    $dir = dude_connection(true);
    if (is_file($dir . '/status')) {
        dude_reply(409, 'error The connection id is in use.');
    }

    touch($dir . '/seen');
    $socket = @stream_socket_client('tcp://' . $name, $errno, $error, DUDE_CONNECT_SECONDS);
    if ($socket === false) {
        $status = 'error The tunnel script cannot connect to ' . $name . ': ' . $error;
        dude_write($dir . '/status', $status);
        dude_reply(502, $status);
    }

    stream_set_blocking($socket, false);
    dude_write($dir . '/status', 'open');
    $up = 0;
    $down = 0;
    $beat = 0;
    $asked = false;
    while (true) {
        clearstatcache();
        $now = time();
        if ($now !== $beat) {
            touch($dir . '/alive');
            $beat = $now;
        }

        $seen = @filemtime($dir . '/seen');
        if (is_file($dir . '/close') || $seen === false || $now - $seen > DUDE_IDLE_SECONDS) {
            $asked = true;
            break;
        }

        // DUDE's bytes, in order, to the database server.
        $busy = false;
        while (is_file($dir . '/u' . $up)) {
            $data = (string)file_get_contents($dir . '/u' . $up);
            @unlink($dir . '/u' . $up);
            $up++;
            $busy = true;
            if (!dude_send_all($socket, $data)) {
                break 2;
            }
        }

        // The database server's bytes, in numbered files DUDE reads.
        $read = array($socket);
        $write = null;
        $except = null;
        $ready = @stream_select($read, $write, $except, 0, $busy ? 0 : 20000);
        if ($ready === false) {
            break;
        }

        if ($ready > 0) {
            $buffer = '';
            while (strlen($buffer) < 262144) {
                $chunk = fread($socket, 65536);
                if ($chunk === false || $chunk === '') {
                    break;
                }

                $buffer .= $chunk;
            }

            if ($buffer !== '') {
                dude_write($dir . '/d' . $down, $buffer);
                $down++;
            } elseif (feof($socket)) {
                break;
            }
        }
    }

    fclose($socket);
    if ($asked) {
        dude_remove($dir);
    } else {
        dude_write($dir . '/status', 'closed');
    }

    dude_reply(200, 'closed');
}

function dude_send($encoded)
{
    $seq = dude_number('s');
    $data = dude_field('d');
    if ($encoded) {
        $data = base64_decode($data, true);
        if ($data === false) {
            dude_reply(400, 'error The bytes are not base64.');
        }
    }

    if (strlen($data) > DUDE_MAX_BYTES) {
        dude_reply(413, 'error More than ' . DUDE_MAX_BYTES . ' bytes were sent at once.');
    }

    $dir = dude_connection(true);
    $status = @file_get_contents($dir . '/status');
    if ($status !== false && $status !== 'open') {
        dude_reply(410, 'error The connection is closed.');
    }

    dude_write($dir . '/u' . $seq, $data);
    @touch($dir . '/seen');
    dude_reply(200, 'ok');
}

function dude_recv($encoded)
{
    $from = dude_number('s');
    @set_time_limit(DUDE_POLL_SECONDS + 30);
    $dir = dude_connection(false);
    $deadline = microtime(true) + DUDE_POLL_SECONDS;
    while (true) {
        clearstatcache();
        if (is_dir($dir)) {
            @touch($dir . '/seen');

            // Asking from number s on says the bytes before it arrived.
            for ($k = $from - 1; $k >= 0 && is_file($dir . '/d' . $k); $k--) {
                @unlink($dir . '/d' . $k);
            }

            // The status is read first: when it says closed, every file of bytes was written before it.
            $status = @file_get_contents($dir . '/status');
            $data = '';
            $next = $from;
            while (strlen($data) < DUDE_MAX_BYTES && is_file($dir . '/d' . $next)) {
                $data .= (string)file_get_contents($dir . '/d' . $next);
                $next++;
            }

            if ($data !== '') {
                dude_reply(200, 'data ' . $next, $encoded ? base64_encode($data) : $data);
            }

            if ($status === 'closed') {
                dude_remove($dir);
                dude_reply(200, 'closed ' . $next);
            }

            if ($status !== false && $status !== 'open') {
                dude_remove($dir);
                dude_reply(502, $status);
            }

            $alive = @filemtime($dir . '/alive');
            if ($status === 'open' && $alive !== false && time() - $alive > 15) {
                dude_remove($dir);
                dude_reply(502, 'error The connection ended on the web server.');
            }
        }

        if (microtime(true) >= $deadline) {
            dude_reply(200, 'wait ' . $from);
        }

        usleep(10000);
    }
}

function dude_close()
{
    $dir = dude_connection(false);
    if (is_dir($dir)) {
        if (@file_get_contents($dir . '/status') === 'open') {
            dude_write($dir . '/close', '1');
        } else {
            dude_remove($dir);
        }
    }

    dude_reply(200, 'ok');
}

if (!isset($_SERVER['REQUEST_METHOD']) || $_SERVER['REQUEST_METHOD'] !== 'POST') {
    dude_reply(405, 'error This is the HTTP tunnel script of DUDE; it answers DUDE only.');
}

if (strlen($DUDE_TOKEN) < 16 || $DUDE_TOKEN === '__DUDE' . '_TOKEN__') {
    dude_reply(500, 'error The tunnel script has no token: save it from DUDE again.');
}

if (!hash_equals($DUDE_TOKEN, dude_field('t'))) {
    dude_reply(403, 'error The tunnel script refused the token.');
}

$encoded = dude_field('e') === '1';
switch (dude_field('a')) {
    case 'check':
        dude_check();
        break;
    case 'open':
        dude_open();
        break;
    case 'send':
        dude_send($encoded);
        break;
    case 'recv':
        dude_recv($encoded);
        break;
    case 'close':
        dude_close();
        break;
}

dude_reply(400, 'error The tunnel script does not know that action.');
