// Lets Tests call the named actions of a Debug build's IDE (od.*), which DevFlow's agent offers over HTTP on the desktop. Only with ?test=1.

let start = null;
let lastId = 0;
/** id -> { resolve, reject } */
const calls = new Map();

export const testActions = {
	/** The IDE is there: `start` gets { id, name, arguments } as JSON. */
	connect(startAction) {
		start = startAction;
	},

	answer(id, result, error) {
		const call = calls.get(id);
		calls.delete(id);
		if (error)
			call.reject(new Error(error));
		else
			call.resolve(result);
	},

	run(name, ...values) {
		return new Promise((resolve, reject) => {
			calls.set(++lastId, { resolve, reject });
			start(JSON.stringify({ id: lastId, name, arguments: values }));
		});
	},
};
