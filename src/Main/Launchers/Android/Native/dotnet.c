// The `dotnet` program that the IDE starts on Android. An application may only run files that were installed with its package, so this
// small program is one of them (libdotnet.so). It hands its folder, arguments and environment to the build process, or for `exec` to the
// design host's, and copies back what that writes. The protocol is described in Shared/Ide/WorkerProtocol.cs.
#include <errno.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

#ifndef MSG_NOSIGNAL
#define MSG_NOSIGNAL 0 // macOS, where only the tests run
#endif

enum { FAILED = 134, EXIT_CODE = 3 };

extern char **environ;

static void send_all(int s, const void *data, size_t size)
{
	for (const char *p = data; size > 0;) {
		ssize_t n = send(s, p, size, MSG_NOSIGNAL);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0) {
			fprintf(stderr, "dotnet: the process doing the work is gone\n");
			exit(FAILED);
		}
		p += n;
		size -= n;
	}
}

static void send_int(int s, uint32_t value)
{
	send_all(s, &value, sizeof value);
}

static void send_text(int s, const char *text)
{
	uint32_t size = strlen(text);
	send_int(s, size);
	send_all(s, text, size);
}

static void receive(int s, void *data, size_t size)
{
	for (char *p = data; size > 0;) {
		ssize_t n = recv(s, p, size, 0);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0) {
			fprintf(stderr, "dotnet: the process doing the work ended\n");
			exit(FAILED);
		}
		p += n;
		size -= n;
	}
}

static void write_all(int descriptor, const char *data, size_t size)
{
	while (size > 0) {
		ssize_t n = write(descriptor, data, size);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0)
			exit(FAILED);
		data += n;
		size -= n;
	}
}

static int connect_to(const char *path)
{
	struct sockaddr_un address = { .sun_family = AF_UNIX };
	if (!path || strlen(path) >= sizeof address.sun_path) {
		fprintf(stderr, "dotnet: the variable with the socket's path (OD_BUILD_SOCKET, OD_DESIGN_SOCKET or OD_PROGRAM_SOCKET) is not set\n");
		exit(FAILED);
	}
	strcpy(address.sun_path, path);
	for (int i = 0; i < 100; i++) { // the process may just be starting
		int s = socket(AF_UNIX, SOCK_STREAM, 0);
		if (connect(s, (struct sockaddr *)&address, sizeof address) == 0)
			return s;
		close(s);
		usleep(100000);
	}
	fprintf(stderr, "dotnet: no process to do the work: %s\n", strerror(errno));
	exit(FAILED);
}

// Which process does the work.
static const char *socket_variable(const char *argument)
{
	size_t length = strlen(argument);
	if (strcmp(argument, "exec") == 0)
		return "OD_DESIGN_SOCKET";
	return length > 4 && strcmp(argument + length - 4, ".dll") == 0 ? "OD_PROGRAM_SOCKET" : "OD_BUILD_SOCKET";
}

int main(int argc, char **argv)
{
	char pid[16];
	snprintf(pid, sizeof pid, "%d", getpid());
	setenv("OD_DOTNET_PID", pid, 1); // the process that the IDE knows
	int s = connect_to(getenv(socket_variable(argc > 1 ? argv[1] : "")));

	char folder[4096];
	send_text(s, getcwd(folder, sizeof folder) ? folder : "/");
	send_int(s, argc - 1);
	for (int i = 1; i < argc; i++)
		send_text(s, argv[i]);
	int count = 0;
	while (environ[count])
		count++;
	send_int(s, count);
	for (int i = 0; i < count; i++)
		send_text(s, environ[i]);

	// This program being killed closes the socket, which cancels the work.
	for (;;) {
		static char data[65536];
		uint32_t head[2]; // the descriptor to write to and the size, or EXIT_CODE and the code
		receive(s, head, sizeof head);
		if (head[0] == EXIT_CODE)
			return head[1];
		for (uint32_t left = head[1]; left > 0;) {
			uint32_t size = left < sizeof data ? left : sizeof data;
			receive(s, data, size);
			write_all(head[0], data, size);
			left -= size;
		}
	}
}
